"""Partes puras do checklist do release (scripts/release_checklist.py)."""
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import release_checklist as checklist  # noqa: E402


class ParseMergesTests(unittest.TestCase):
    def test_keeps_only_pull_request_merges_with_title(self):
        log = ("a1\x1fMerge pull request #12 from org/feat/x\x1f\nfeat: tela nova\n\nCloses #9\x1e"
               "b2\x1ffix: commit direto\x1fcorpo\x1e"
               "c3\x1fMerge branch 'main' into developer\x1f\x1e")
        self.assertEqual(checklist.parse_merges(log), [(12, "feat: tela nova", "\nfeat: tela nova\n\nCloses #9")])


class ClosedIssuesTests(unittest.TestCase):
    def test_keywords_and_repository(self):
        body = "Closes #5, fixes #6 e resolve Hemodinks/hemodinks-api#7; ver #8; closes Outro/repo#9"
        self.assertEqual(checklist.closed_issues(body, "Hemodinks/hemodinks-api"), {5, 6, 7})

    def test_empty_body(self):
        self.assertEqual(checklist.closed_issues(None, "a/b"), set())


class MigrationTests(unittest.TestCase):
    def test_new_migrations_ignores_designer_and_snapshot(self):
        files = [
            "HemodinksAPI.Infrastructure/Data/Migrations/20261217194136_AddUsoSistemaContador.cs",
            "HemodinksAPI.Infrastructure/Data/Migrations/20261217194136_AddUsoSistemaContador.Designer.cs",
            "HemodinksAPI.Infrastructure/Data/Migrations/AppDbContextModelSnapshot.cs",
            "HemodinksAPI.Infrastructure/Data/Migrations/20261201000000_Primeira.cs",
            "docs/x.md",
        ]
        self.assertEqual(checklist.new_migrations(files), ["20261201000000_Primeira", "20261217194136_AddUsoSistemaContador"])

    def test_destructive_only_in_up(self):
        source = ("protected override void Up(MigrationBuilder b) { b.RenameColumn(); b.AddColumn(); }\n"
                  "protected override void Down(MigrationBuilder b) { b.DropTable(); }")
        self.assertEqual(checklist.destructive_operations(source), ["RenameColumn"])
        self.assertEqual(checklist.destructive_operations("void Up() { b.CreateTable(); } void Down() { b.DropTable(); }"), [])

    def test_markers_missing(self):
        contents = {
            "scripts/ValidateRestoredDatabase.sql": "-- 20261217194136_AddUsoSistemaContador",
            "HemodinksAPI.Tests/RestoreDatabaseIntegrityTests.cs": "\"20261217194136\"",
        }
        self.assertEqual(checklist.markers_missing("20261217194136_AddUsoSistemaContador", contents.get),
                         ["docs/issue-184-backup-recovery.md"])


class DeploySensitiveTests(unittest.TestCase):
    def test_classifies_paths(self):
        files = [".github/workflows/ci.yml", "HemodinksAPI.Api/appsettings.Production.json", "HemodinksAPI.Workers/Dockerfile",
                 "infra/main.bicep", "docker-compose.yml", "HemodinksAPI.Api/Program.cs"]
        self.assertEqual(checklist.deploy_sensitive(files), sorted(files[:5]))


class ValidRefTests(unittest.TestCase):
    def test_accepts_branch_names(self):
        for ref in ("main", "developer", "release/2027-01", "fix_x.1"):
            self.assertEqual(checklist.valid_ref(ref), ref)

    def test_rejects_option_like_traversal_and_url_characters(self):
        for ref in ("-x", "--output=a", "a..b", "../main", "main?x=1", "main#a", "a b", "", "dev/", "x.lock"):
            with self.subTest(ref=ref), self.assertRaises(checklist.argparse.ArgumentTypeError):
                checklist.valid_ref(ref)


if __name__ == "__main__":
    unittest.main()
