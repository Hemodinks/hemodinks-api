"""Fail CI for missing results, failures or silent skips in the selected suite."""
import argparse
from collections import Counter
from pathlib import Path
import sys
import xml.etree.ElementTree as ET

NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
SQL_REQUIRED = {
    "HemodinksAPI.Tests.PatientUserTenantSqlServerTests.SqlServer_RejectsCrossClinicPatientAndUserRelationships",
    "HemodinksAPI.Tests.AReceberSqlServerTests.AReceber_TranslatesOnSqlServer_AndIsolatesClinics",
    "HemodinksAPI.Tests.PagoXCombinadoSqlServerTests.PagoXCombinado_TranslatesOnSqlServer_AndIsolatesClinics",
    "HemodinksAPI.Tests.SurgeryTypeSqlServerTests.SurgeryType_MigrationBackfillsLegacyRowsAndAllowsOldWritersWithoutChangingExistingData",
    "HemodinksAPI.Tests.SurgeryTypeSqlServerTests.SurgeryType_RollbackRefusesUrgencyInEitherTableBeforeChangingSchemaOrData",
    "HemodinksAPI.Tests.SurgeryTypeSqlServerTests.SurgeryType_EmAutorizacaoIsAcceptedAndRollbackRefusesItInEitherTable",
    "HemodinksAPI.Tests.SurgeryStatusSqlServerTests.SurgeryStatus_MigrationBackfillsFromConsolidationDateAndAllowsOldWriters",
    "HemodinksAPI.Tests.EventCreatorMigrationTests.CreatorMigration_PreservesLegacyUnknownCreatorAndRejectsCrossClinicAtDatabaseBoundary",
    "HemodinksAPI.Tests.PacienteCommandHandlerTests.InativarPaciente_SqlServer_PreservaDadosERespeitaTenant",
    "HemodinksAPI.Tests.RefreshTokenFamilySqlServerTests.SqlServer_TokenTwoRotationsBack_RevokesSessionAndFamilyHoldsOnlyHashes",
    "HemodinksAPI.Tests.RefreshTokenFamilySqlServerTests.SqlServer_ConcurrentRotation_LoserGetsConflictAndLeavesNoFamilyRow",
    "HemodinksAPI.Tests.RefreshTokenFamilySqlServerTests.SqlServer_RefreshPurgesExpiredFamilyRows_AndDeletingSessionCascades",
    "HemodinksAPI.Tests.RefreshTokenFamilySqlServerTests.SqlServer_FamilyTokenFromClinicA_NeverRevokesOrRenewsSessionsOfClinicB",
    # #471: localmente sem Full-Text Search ele e ignorado; no CI (imagem com FTS) tem de rodar e passar.
    "HemodinksAPI.Tests.EventReminderProcessorConcurrencyTests.ProcessDueReminders_ClaimsEventBeforeSendingAcrossReplicas",
}
BROWSER_REQUIRED = {
    f'HemodinksAPI.Tests.LoginBrowserTests.Browser_UsesRealApi(scenario: "{scenario}")'
    for scenario in ("individual", "selection", "pin", "invalid-pin", "anonymous",
                     "anonymous-write", "cross-tenant", "operator-swap", "replay", "cancel",
                     "layout", "bootstrap-lock")
}


def check(paths, suite):
    # Aceita um TRX ou varios (partes paralelas do CI): o conjunto e avaliado como uma suite so.
    if isinstance(paths, (str, Path)):
        paths = [paths]
    results = [result for path in paths for result in ET.parse(path).getroot().findall(".//t:UnitTestResult", NS)]
    if not results:
        raise ValueError("TRX contains no executed tests")
    if any(result.get("outcome") != "Passed" for result in results):
        raise ValueError("TRX contains failed, skipped or incomplete tests")
    # O TRX do xUnit 4 (Microsoft.Testing.Platform) escapa aspas de argumentos: (scenario: \"pin\").
    names = [(result.get("testName") or "").replace('\\"', '"') for result in results]
    ids = [result.get("testId") for result in results]
    if any(not test_id for test_id in ids) or len(set(ids)) != len(ids):
        raise ValueError("TRX contains missing or duplicate test IDs")
    required = BROWSER_REQUIRED if suite == "login-e2e" else SQL_REQUIRED
    if not required.issubset(names):
        raise ValueError("TRX is missing required scenarios for this suite")
    if any(Counter(names)[name] != 1 for name in required):
        raise ValueError("TRX contains duplicate required scenarios")
    if suite == "login-e2e" and (set(names) != required or len(names) != len(required)):
        raise ValueError("Login E2E must execute exactly the 12 API browser scenarios")
    if suite == "api" and any(".LoginBrowserTests." in name for name in names):
        raise ValueError("Run browser scenarios through the separate login E2E gate")
    print(f"{suite}: {len(results)} passed, zero skipped; required scenarios present")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--suite", required=True, choices=("api", "login-e2e"))
    parser.add_argument("trx", type=Path, nargs="+")
    args = parser.parse_args()
    try:
        check(args.trx, args.suite)
    except (OSError, ET.ParseError, ValueError) as error:
        # Do not print test stdout, connection strings or arbitrary TRX payloads.
        print(f"Test results gate failed: {type(error).__name__}: {error if isinstance(error, ValueError) else 'missing or invalid TRX'}", file=sys.stderr)
        sys.exit(1)
