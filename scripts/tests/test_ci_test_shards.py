import importlib.util
from pathlib import Path
import re
import unittest

ROOT = Path(__file__).parents[2]
spec = importlib.util.spec_from_file_location("shards", ROOT / "scripts" / "ci_test_shards.py")
shards = importlib.util.module_from_spec(spec)
spec.loader.exec_module(shards)


def matches(filter_text, fqn):
    """Avaliador minimo do filtro gerado: termos com & (parte 1) ou | entre parenteses (partes listadas)."""
    if filter_text.startswith("("):
        return any(term.split("~", 1)[1] in fqn for term in filter_text[1:-1].split("|"))
    for term in filter_text.split("&"):
        if term.startswith("FullyQualifiedName!~") and term.split("~", 1)[1] in fqn:
            return False
    return True


class ShardFilterTests(unittest.TestCase):
    def test_every_test_runs_in_exactly_one_shard(self):
        lists = shards.listed_parts()
        filters = [shards.test_filter(part, lists) for part in range(1, shards.PARTS + 1)]
        listed = [name for classes in lists.values() for name in classes]
        samples = [f"{name}.Metodo(x: 1)" for name in listed] + [
            "HemodinksAPI.Tests.ClasseNova.Teste",
            "HemodinksAPI.Tests.SessionRenewalEndpointTestsExtra.Teste",  # prefixo de uma classe listada
            "HemodinksAPI.Tests.PacienteCommandHandlerTests.InativarPaciente_SqlServer_PreservaDadosERespeitaTenant",
        ]
        for fqn in samples:
            self.assertEqual(1, sum(matches(f, fqn) for f in filters), fqn)
        for f in filters:
            self.assertFalse(matches(f, "HemodinksAPI.Tests.LoginBrowserTests.Browser_UsesRealApi"))

    def test_listed_part_filter_takes_only_its_own_classes(self):
        lists = shards.listed_parts()
        for part, own in lists.items():
            f = shards.test_filter(part, lists)
            for other, classes in lists.items():
                for name in classes:
                    self.assertEqual(other == part, matches(f, f"{name}.Metodo"), (part, name))
            self.assertFalse(matches(f, "HemodinksAPI.Tests.ClasseNova.Teste"), part)

    def test_gate_requires_one_named_trx_per_part(self):
        workflow = (ROOT / ".github" / "workflows" / "ci.yml").read_text(encoding="utf-8")
        self.assertIn('--report-xunit-trx-filename "test-results-$TEST_PART.trx"', workflow)
        self.assertIn('file="TestResults/test-results-$part.trx"', workflow)
        self.assertIn('for part in $(seq 1 "$parts"); do', workflow)

    def test_parts_match_the_ci_matrix(self):
        workflow = (ROOT / ".github" / "workflows" / "ci.yml").read_text(encoding="utf-8")
        matrix = re.search(r"part: \[([0-9, ]+)\]", workflow).group(1)
        self.assertEqual([int(p) for p in matrix.split(",")], list(range(1, shards.PARTS + 1)))
        self.assertIn(f"/{shards.PARTS})", workflow)
        for part in range(2, shards.PARTS + 1):
            self.assertTrue(shards.list_path(part).exists(), part)

    def test_listed_classes_exist_in_the_test_project(self):
        sources = "\n".join(p.read_text(encoding="utf-8") for p in (ROOT / "HemodinksAPI.Tests").rglob("*.cs")
                            if "/bin/" not in p.as_posix() and "/obj/" not in p.as_posix())
        for classes in shards.listed_parts().values():
            for name in classes:
                short = name.rsplit(".", 1)[1]
                self.assertRegex(sources, rf"\bclass {re.escape(short)}\b", name)

    def test_invalid_lists_are_rejected(self):
        bad = ROOT / "scripts" / "tests" / "_shard_list_tmp.txt"
        try:
            for content in ("", "HemodinksAPI.Tests.LoginBrowserTests\n", "A.B\n", "HemodinksAPI.Tests.X\nHemodinksAPI.Tests.X\n"):
                bad.write_text(content, encoding="utf-8")
                with self.assertRaises(ValueError):
                    shards.shard_classes(bad)
        finally:
            bad.unlink(missing_ok=True)

    def test_class_in_two_lists_is_rejected(self):
        tmp = ROOT / "scripts" / "tests"
        paths = {2: tmp / "_shard_a.txt", 3: tmp / "_shard_b.txt"}
        try:
            paths[2].write_text("HemodinksAPI.Tests.X\n", encoding="utf-8")
            paths[3].write_text("HemodinksAPI.Tests.Y\nHemodinksAPI.Tests.X\n", encoding="utf-8")
            with self.assertRaises(ValueError):
                shards.listed_parts(3, paths.get)
        finally:
            for path in paths.values():
                path.unlink(missing_ok=True)


if __name__ == "__main__":
    unittest.main()
