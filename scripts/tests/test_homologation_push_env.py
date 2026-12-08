"""#470: o publish-homologation grava as variaveis Push__ no Render sem expor valores.

Executa o script do proprio passo do workflow com um curl falso (sem rede) e confere: sem secrets so avisa;
configuracao parcial ou fora do formato bloqueia antes de gravar; os valores so vao pelo stdin do curl.
"""
from pathlib import Path
import os
import re
import shutil
import stat
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
WORKFLOW = ROOT / ".github/workflows/publish-homologation.yml"
STEP_NAME = "Configure Web Push (VAPID) on Render"

PUBLIC = "B" + "a" * 86
PRIVATE = "c" * 43
SUBJECT = "mailto:contato@example.com"
VALID = {"PUSH_VAPID_PUBLIC_KEY": PUBLIC, "PUSH_VAPID_PRIVATE_KEY": PRIVATE, "PUSH_VAPID_SUBJECT": SUBJECT}


def find_bash() -> str | None:
    # No Windows, "bash" no PATH costuma ser o do WSL; o do Git for Windows roda o script igual ao runner Linux.
    git_bash = Path(os.environ.get("ProgramFiles", r"C:\Program Files")) / "Git" / "bin" / "bash.exe"
    if os.name == "nt" and git_bash.exists():
        return str(git_bash)
    return shutil.which("bash")


BASH = find_bash()


def deploy_job() -> str:
    text = WORKFLOW.read_text(encoding="utf-8")
    return re.search(r"^  deploy:\n(.*?)(?=^  [\w-]+:|\Z)", text, re.M | re.S).group(1)


def step_text() -> str:
    return deploy_job().split(f"      - name: {STEP_NAME}\n", 1)[1].split("      - name:", 1)[0]


def step_script() -> str:
    lines = step_text().split("        run: |\n", 1)[1].splitlines()
    body = []
    for line in lines:
        if line.strip() and not line.startswith(" " * 10):
            break
        body.append(line[10:])
    return "\n".join(body) + "\n"


def write_executable(path: Path, content: str) -> None:
    path.write_text(content, encoding="utf-8", newline="\n")
    path.chmod(path.stat().st_mode | stat.S_IEXEC)


@unittest.skipUnless(BASH, "bash indisponivel")
class PushEnvStepTests(unittest.TestCase):
    def run_step(self, secrets: dict[str, str]):
        with tempfile.TemporaryDirectory() as tmp:
            tmp_path = Path(tmp)
            bin_dir = tmp_path / "bin"
            bin_dir.mkdir()
            calls = tmp_path / "calls"
            calls.mkdir()
            # curl falso: guarda argumentos e corpo (stdin) de cada chamada, sem rede.
            write_executable(bin_dir / "curl", f"""#!/usr/bin/env bash
n=$(find "{calls.as_posix()}" -name '*.args' | wc -l | tr -d ' ')
printf '%s\\n' "$@" > "{calls.as_posix()}/$n.args"
cat > "{calls.as_posix()}/$n.body"
""")
            if not shutil.which("jq"):
                python = Path(sys.executable).as_posix()
                write_executable(bin_dir / "jq", f"""#!/usr/bin/env bash
# Substituto minimo de: jq -n --arg value "$X" '{{value: $value}}'
exec "{python}" -c 'import json,sys; print(json.dumps({{"value": sys.argv[1]}}))' "$4"
""")
            # PATH ajustado dentro do bash (no Git Bash o caminho precisa de cygpath); sem o curl falso, aborta antes da rede.
            preamble = """if command -v cygpath >/dev/null 2>&1; then FAKE_BIN=$(cygpath -u "$FAKE_BIN"); fi
export PATH="$FAKE_BIN:$PATH"
[ "$(command -v curl)" = "$FAKE_BIN/curl" ] || { echo "curl falso fora do PATH" >&2; exit 99; }
"""
            script = tmp_path / "step.sh"
            script.write_text(preamble + step_script(), encoding="utf-8", newline="\n")
            env = {k: v for k, v in os.environ.items() if not k.startswith("PUSH_VAPID_")}
            env.update(secrets)
            env.update({"RENDER_API_KEY": "rnd_FAKE_KEY", "RENDER_SERVICE_ID": "srv-test", "FAKE_BIN": str(bin_dir)})
            result = subprocess.run([BASH, script.as_posix()], env=env, capture_output=True, text=True, timeout=60)
            recorded = []
            for index in range(len(list(calls.glob("*.args")))):
                recorded.append(((calls / f"{index}.args").read_text(encoding="utf-8").splitlines(),
                                 (calls / f"{index}.body").read_text(encoding="utf-8")))
            return result, recorded

    def assert_no_value_leaked(self, result, recorded=()):
        output = result.stdout + result.stderr
        for value in (PUBLIC, PRIVATE, SUBJECT):
            self.assertNotIn(value, output)
            for args, _ in recorded:
                self.assertNotIn(value, "\n".join(args))

    def test_without_secrets_only_warns_and_keeps_render(self):
        result, recorded = self.run_step({})
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("::notice::", result.stdout)
        self.assertEqual(recorded, [])

    def test_partial_configuration_blocks_before_writing(self):
        for missing in VALID:
            with self.subTest(missing=missing):
                partial = {k: v for k, v in VALID.items() if k != missing}
                result, recorded = self.run_step(partial)
                self.assertEqual(result.returncode, 1)
                self.assertIn("::error::", result.stdout)
                self.assertEqual(recorded, [])
                self.assert_no_value_leaked(result)

    def test_invalid_format_blocks_without_printing_values(self):
        invalid = [
            {"PUSH_VAPID_PUBLIC_KEY": "B" + "a" * 85},
            {"PUSH_VAPID_PUBLIC_KEY": "A" + "a" * 86},
            {"PUSH_VAPID_PRIVATE_KEY": "c" * 42 + "="},
            {"PUSH_VAPID_SUBJECT": "contato@example.com"},
            {"PUSH_VAPID_SUBJECT": "http://example.com"},
        ]
        for change in invalid:
            with self.subTest(change=list(change)):
                result, recorded = self.run_step({**VALID, **change})
                self.assertEqual(result.returncode, 1)
                self.assertIn("::error::", result.stdout)
                self.assertEqual(recorded, [])
                for value in change.values():
                    self.assertNotIn(value, result.stdout + result.stderr)

    def test_writes_the_three_variables_with_values_only_on_stdin(self):
        result, recorded = self.run_step(VALID)
        self.assertEqual(result.returncode, 0, result.stderr)
        urls = [args[-1] for args, _ in recorded]
        self.assertEqual(urls, [f"https://api.render.com/v1/services/srv-test/env-vars/{name}"
                                for name in ("Push__VapidPublicKey", "Push__VapidPrivateKey", "Push__Subject")])
        bodies = [body.strip() for _, body in recorded]
        for body, value in zip(bodies, (PUBLIC, PRIVATE, SUBJECT)):
            self.assertRegex(body, r'^\{\s*"value":\s*"' + re.escape(value) + r'"\s*\}$')
        for args, _ in recorded:
            self.assertIn("--data-binary", args)
            self.assertIn("@-", args)
            self.assertIn("--fail", args)
        self.assert_no_value_leaked(result, recorded)


class PushEnvWiringTests(unittest.TestCase):
    def test_step_runs_in_deploy_before_render_deploy_with_homologation_secrets(self):
        body = deploy_job()
        step = step_text()
        self.assertLess(body.index("Configure New Relic APM on Render"), body.index(STEP_NAME))
        self.assertLess(body.index(STEP_NAME), body.index("Deploy the verified commit and wait for Render"))
        for name in ("PUBLIC_KEY", "PRIVATE_KEY", "SUBJECT"):
            self.assertIn(f"PUSH_VAPID_{name}: ${{{{ secrets.HOMOLOGATION_PUSH_VAPID_{name} }}}}", step)
        self.assertNotIn("if:", step)
        self.assertNotRegex(step, r"echo[^\n]*\$PUSH_VAPID_")

    def test_permissions_and_timeouts_are_kept(self):
        text = WORKFLOW.read_text(encoding="utf-8")
        self.assertIn("permissions:\n  contents: read\n  actions: read\n", text)
        self.assertIn("    environment: homologation\n    runs-on: ubuntu-latest\n    timeout-minutes: 45\n", text)


if __name__ == "__main__":
    unittest.main()
