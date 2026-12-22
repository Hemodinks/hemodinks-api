#!/usr/bin/env python3
"""Filtros complementares das partes do "Build and test" da API.

Partes 2..N: so as classes listadas em ci-test-shard-<parte>.txt. Parte 1: todo o resto (exceto LoginBrowserTests,
que roda no gate de login proprio), inclusive qualquer classe nova. Juntas, executam cada teste exatamente uma vez;
o gate "Build and test" confere o resultado combinado (zero falhas, zero ignorados, IDs unicos, testes SQL
obrigatorios e um TRX por parte).

    python3 -B scripts/ci_test_shards.py 1         # imprime o --filter da parte 1
    python3 -B scripts/ci_test_shards.py --parts   # imprime o numero de partes (deve bater com a matriz do ci.yml)
"""
from pathlib import Path
import re
import sys

PARTS = 3
HERE = Path(__file__).parent
EXCLUDED = "FullyQualifiedName!~LoginBrowserTests"
CLASS_NAME = re.compile(r"^HemodinksAPI\.Tests\.[A-Za-z_][A-Za-z0-9_]*$")


def list_path(part: int) -> Path:
    return HERE / f"ci-test-shard-{part}.txt"


def shard_classes(path: Path) -> list[str]:
    classes = [line.strip() for line in path.read_text(encoding="utf-8").splitlines()
               if line.strip() and not line.lstrip().startswith("#")]
    for name in classes:
        if not CLASS_NAME.match(name) or "LoginBrowserTests" in name:
            raise ValueError(f"classe invalida em {path.name}: {name}")
    if len(set(classes)) != len(classes):
        raise ValueError(f"classe repetida em {path.name}")
    if not classes:
        raise ValueError(f"{path.name} vazia")
    return classes


def listed_parts(parts: int = PARTS, path_for=list_path) -> dict[int, list[str]]:
    """Listas das partes 2..N; uma classe so pode estar em uma lista."""
    lists = {part: shard_classes(path_for(part)) for part in range(2, parts + 1)}
    seen = {}
    for part, classes in lists.items():
        for name in classes:
            if name in seen:
                raise ValueError(f"{name} esta nas partes {seen[name]} e {part}")
            seen[name] = part
    return lists


def test_filter(shard: int, lists: dict[int, list[str]]) -> str:
    # Ponto final: "X." nao casa com uma classe "XY" (FullyQualifiedName e Namespace.Classe.Metodo).
    if shard == 1:
        every = [name for classes in lists.values() for name in classes]
        return "&".join([EXCLUDED] + [f"FullyQualifiedName!~{name}." for name in every])
    if shard in lists:
        return "(" + "|".join(f"FullyQualifiedName~{name}." for name in lists[shard]) + ")"
    raise ValueError(f"parte deve ser de 1 a {len(lists) + 1}")


if __name__ == "__main__":
    if sys.argv[1:] == ["--parts"]:
        print(PARTS)
        sys.exit(0)
    if len(sys.argv) != 2 or not sys.argv[1].isdigit() or not 1 <= int(sys.argv[1]) <= PARTS:
        print(f"uso: ci_test_shards.py 1..{PARTS} | --parts", file=sys.stderr)
        sys.exit(2)
    print(test_filter(int(sys.argv[1]), listed_parts()))
