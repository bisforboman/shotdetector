"""Time the same shotdetect built different ways (net10.0 against net11.0, JIT or Native AOT), interleaved on one machine.

Usage: python tools/bench_dotnet.py <video>... --exe NAME=path/to/shotdetect --exe NAME=path ... [--runs 5]
                                    [--detector content] [--report table.md]

The first --exe is the baseline. Each round runs every build once per video, in turn, so a machine that slows down slows
them all. Times are medians (bench.py's wall and CPU of the whole process tree). Exits 1 if a build's scene list or stats
differ from the baseline's. net11.yml runs it.
"""
import argparse
import sys
import tempfile
from pathlib import Path
from statistics import median

from bench import run


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("videos", nargs="+")
    ap.add_argument("--exe", action="append", required=True, metavar="NAME=PATH")
    ap.add_argument("--runs", type=int, default=5)
    ap.add_argument("--detector", default="content")
    ap.add_argument("--report", help="also write the table to this file")
    a = ap.parse_args()
    exes = dict(e.split("=", 1) for e in a.exe)
    table = ["| Video | Build | Wall | CPU | Wall vs first | CPU vs first |", "|---|---|---|---|---|---|"]
    failed = False
    with tempfile.TemporaryDirectory() as tmp:
        for video in a.videos:
            times = {name: [] for name in exes}
            for _ in range(a.runs):
                for name, exe in exes.items():
                    times[name].append(run([exe, "-i", video, "-d", a.detector])[:2])
            # The results, once each and untimed.
            results = {}
            for name, exe in exes.items():
                csv, stats = Path(tmp) / "shots.csv", Path(tmp) / "stats.csv"
                run([exe, "-i", video, "-d", a.detector, "--csv", str(csv), "--stats", str(stats)])
                results[name] = csv.read_bytes(), stats.read_bytes()
            first = next(iter(exes))
            wall0, cpu0 = (median(t[i] for t in times[first]) for i in (0, 1))
            for name in exes:
                wall, cpu = (median(t[i] for t in times[name]) for i in (0, 1))
                table.append(f"| {Path(video).name} | {name} | {wall:.2f} s | {cpu:.2f} s | {wall / wall0:.2f}x | "
                             f"{cpu / cpu0 if cpu0 else 0:.2f}x |")
                if results[name] != results[first]:
                    failed = True
                    print(f"::error::{Path(video).name}: {name}'s scene list or stats differ from {first}'s")
    print("\n".join(table))
    if a.report:
        Path(a.report).write_text("\n".join(table) + "\n", encoding="utf-8")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
