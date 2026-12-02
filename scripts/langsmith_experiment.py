"""Run the PlotTwist assistant over a LangSmith dataset as an experiment, once per mode.

Needs the API running (dotnet run --project src/PlotTwist.Api). Usage:
    uv run --python 3.12 --with langsmith --with httpx scripts/langsmith_experiment.py [--modes tool context]
"""

import argparse
import json
import os
import re
from pathlib import Path

import httpx

ROOT = Path(__file__).resolve().parent.parent


def load_settings() -> None:
    # Same settings as the app: appsettings.json, then the gitignored appsettings.Local.json; env wins.
    for name in ("appsettings.json", "appsettings.Local.json"):
        path = ROOT / name
        if path.exists():
            for key, value in json.loads(path.read_text()).items():
                if key in ("LANGSMITH_API_KEY", "LANGSMITH_ENDPOINT", "LANGSMITH_WORKSPACE_ID"):
                    os.environ.setdefault(key, value)


load_settings()
from langsmith import Client  # noqa: E402  (reads the environment set above)

CITATION = re.compile(r"(?P<title>[A-Z0-9][^()\n*\[\]]{0,80}?)\s*\((?P<year>(18|19|20)\d{2})\)")


def cited_in(answer: str) -> set[tuple[str, int]]:
    # Context mode can echo the search provider's "[SourceDocName: Title (Year), ...]" markup.
    return {
        (m["title"].strip(' *"_').removeprefix("SourceDocName:").strip(), int(m["year"]))
        for m in CITATION.finditer(answer)
    }


def same_movie(cited: tuple[str, int], title: str, year: int) -> bool:
    # The dataset says "The Goonies"; the database stores "Goonies, The".
    def norm(t: str) -> str:
        t = t.lower().strip(' *"_')
        if t.endswith(", the"):
            t = t[:-5]
        return t.removeprefix("the ")

    return cited[1] == year and norm(cited[0]) == norm(title)


def make_target(api: str, mode: str):
    http = httpx.Client(base_url=api, timeout=300)

    def plottwist(inputs: dict) -> dict:
        response = http.post("/movies/ask", json={"question": inputs["question"], "mode": mode})
        response.raise_for_status()
        body = response.json()
        return {
            "answer": body["answer"],
            "searched": body["searched"],
            "retrieved": [{"title": c["title"], "year": c["releaseYear"]} for c in body["citations"]],
            "searches": [s["plot"] for s in body["searches"]],
        }

    return plottwist


# Code graders. names_expected_movie runs in LangSmith (attached to the dataset), so it is not repeated here.
def searched(outputs: dict) -> dict:
    return {"key": "searched", "score": bool(outputs["searched"])}


def expected_movie_retrieved(outputs: dict, reference_outputs: dict) -> dict:
    """Did the search return the right movie? Separates retrieval misses from model mistakes."""
    title, year = reference_outputs["expected_title"], reference_outputs["expected_year"]
    hit = any(same_movie((r["title"], r["year"]), title, year) for r in outputs["retrieved"])
    return {"key": "expected_movie_retrieved", "score": hit}


def no_invented_titles(outputs: dict) -> dict:
    """Every "Title (Year)" in the answer must be one the search returned."""
    invented = [
        f"{t} ({y})"
        for t, y in cited_in(outputs["answer"])
        if not any(same_movie((t, y), r["title"], r["year"]) for r in outputs["retrieved"])
    ]
    return {"key": "no_invented_titles", "score": not invented, "comment": ", ".join(invented) or None}


def no_leaked_markup(outputs: dict) -> dict:
    """The answer is for a person: no retrieval plumbing such as SourceDocName or SourceDocLink."""
    return {"key": "no_leaked_markup", "score": "SourceDoc" not in outputs["answer"]}


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--dataset", default="plottwist-movie-finder")
    parser.add_argument("--modes", nargs="+", default=["tool", "context"], choices=["tool", "context"])
    # 127.0.0.1, not localhost: another process listening on :5180 over IPv6 can win the name lookup.
    parser.add_argument("--api", default="http://127.0.0.1:5180")
    parser.add_argument("--repetitions", type=int, default=1)
    args = parser.parse_args()

    stats = httpx.get(f"{args.api}/movies/stats", timeout=10).json()
    client = Client()
    for mode in args.modes:
        results = client.evaluate(
            make_target(args.api, mode),
            data=args.dataset,
            evaluators=[searched, expected_movie_retrieved, no_invented_titles, no_leaked_markup],
            experiment_prefix=f"plottwist-{mode}",
            metadata={"mode": mode, "stats": stats},
            num_repetitions=args.repetitions,
            max_concurrency=1,  # one local Ollama model
        )
        print(f"{mode}: {results.experiment_name}")


if __name__ == "__main__":
    assert same_movie(("Goonies, The", 1985), "The Goonies", 1985)
    assert same_movie(("The Terminator", 1984), "Terminator, The", 1984)
    assert not same_movie(("Terminator 2", 1991), "The Terminator", 1984)
    assert cited_in('**The Terminator (1984)** is it.') == {("The Terminator", 1984)}
    assert cited_in("[SourceDocName: The Terminator (1984), SourceDocLink: x]") == {("The Terminator", 1984)}
    main()
