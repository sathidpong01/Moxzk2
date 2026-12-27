"""Run after Moxzk.Smoke --oneocr-study read, trial, replay and baseline."""
import json
import math
import statistics
import unicodedata
from pathlib import Path

root = Path("artifacts/comic-translate/oneocr")
kinds = ["Unknown", "Balloon", "FreeText", "SoundEffect", "Aside", "BackgroundText"]
diagnostics = dict(line.split("\t") for line in
                   Path("tests/Moxzk.Smoke/OneOcrStudy.changed.tsv").read_text(encoding="utf-8-sig").splitlines())


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def norm(text, relaxed=False):
    s = unicodedata.normalize("NFC", text.replace("\r\n", "\n"))
    return "".join(s.split()) if relaxed else s


def distance(a, b):
    prev = list(range(len(b)+1))
    for i, x in enumerate(a, 1):
        row = [i]
        for j, y in enumerate(b, 1):
            row.append(min(prev[j]+1, row[-1]+1, prev[j-1]+int(x != y)))
        prev = row
    return prev[-1]


def pairs(order):
    return [sum(x < y for i, x in enumerate(order) for y in order[i+1:]),
            len(order)*(len(order)-1)//2]


def line_order(truth, result):
    # Score only unambiguous matches. Keep the coverage denominator visible.
    labels, lines = ([norm(x, True) for x in s.splitlines()] for s in (truth,result))
    indexes = [lines.index(x) for x in labels if lines.count(x)==labels.count(x)==1]
    return pairs(indexes) + [len(labels)*(len(labels)-1)//2]


def possible_loss(source, replay):
    # Diagnostic only. Preserve the source, show the alternative for review.
    lines = replay["ordered"].splitlines()
    accepted = source.splitlines()
    if not (accepted and replay["rtl"] and len(lines)>len(accepted) and not replay["small"]):
        return False
    for i in range(len(lines)-len(accepted)+1):
        if lines[i:i+len(accepted)] == accepted:
            extra = lines[:i]+lines[i+len(accepted):]
            return all(any("\u3040" <= c <= "\u9fff" for c in text) and
                       any(l["Text"]==text and l["H"]>l["W"] for l in replay["lines"]) for text in extra)
    return False


def collect(folder):
    p = read(folder/"page.json")
    replay = read(folder/"replay.json")
    trials = read(folder/"trial.json") if (folder/"trial.json").exists() else []
    base = folder.parent.parent/"0"/folder.name/"summary.json"
    baseline = read(base) if base.exists() else None
    clean = {s["Id"]:s for s in baseline["steps"]} if baseline else {}
    rows = []
    assert len(replay) == len(p["regions"]) == len(p["reads"])
    for i, (r, info, e) in enumerate(zip(p["regions"], p["reads"], replay)):
        raw = read(folder/f"{i}.json")
        retry = folder/f"{i}-retry.json"
        packet = next((f for f in p["packet"] if f["Id"] == r["Id"]), None)
        a = r["Source"]
        assert (packet or {}).get("Source", "") == a
        native = raw["result"]["Text"]
        lines = raw["lines"]
        source = "\n".join(l["Text"] for l in lines)
        top = "\n".join(l["Text"] for l in sorted(lines, key=lambda l: (
            (l["Bounds"] or {}).get("Top", l["Index"]), (l["Bounds"] or {}).get("Left", 0))))
        x, y = math.floor(r["X"]), math.floor(r["Y"])
        w, h = math.ceil(r["X"]+r["Width"])-x, math.ceil(r["Y"]+r["Height"])-y
        flags = []
        if clean.get(r["Id"],{}).get("backend") == "empty":
            flags.append("noMask")
        if clean.get(r["Id"],{}).get("backend") in ("Tiled", "blocked"):
            flags.append(clean[r["Id"]]["backend"].lower())
        if not a:
            flags.append("filtered" if source else "empty")
        if info["ReviewCandidate"]:
            flags.append("review")
        if retry.exists():
            flags.append("retry")
        if norm(top, True) != norm(native, True):
            flags.append("vertical")
        if e["small"]:
            flags.append("small")
        if e["conflicts"]:
            flags.append("conflict")
        if norm(e["ordered"], True) != norm(a, True) and a:
            flags.append("changed")
        key = f"{folder.name}-{i+1}"
        extra = None
        if key in diagnostics:
            truth = diagnostics[key].replace("|","\n")
            before, after = [distance(norm(truth,True),norm(s,True)) for s in (a,e["ordered"])]
            extra = dict(truth=truth, before=before, after=after)
            flags.append("gain" if after<before else "loss" if after>before else "tie")
        if folder.name.startswith("ja") and r.get("Kind")==1 and possible_loss(a,e):
            flags.append("recover")
        trial = next((dict(t, ref=j+1) for j, t in enumerate(trials) if t["index"] == i), None)
        if trial:
            assert trial["A"]["Text"] == a
            flags.append("truth")
            values = dict(A=a, C=trial["C"]["Text"], D=top, E=e["ordered"],
                          Es=e["filtered"], F=trial["F"]["Text"])
            truth = trial["truth"]
            trial["lineOrder"] = {k:line_order(truth,v) for k,v in values.items()}
            trial["errors"] = {k: [distance(norm(truth, b), norm(v, b)) for b in (False, True)]
                               for k, v in values.items()}
            for k in ("E", "F"):
                delta = trial["errors"][k][1] - trial["errors"]["A"][1]
                if delta:
                    flags.append(k+("better" if delta < 0 else "worse"))
        rows.append(dict(page=Path(p["file"]).name, referenceId=key, diagnostic=extra,
                         regionId=r["Id"], method="A", engine="OneOCR", kind=kinds[r.get("Kind", 0)],
                         bounds=[x,y,w,h], balloon=r.get("Balloon"),
                         cropTransform=dict(x=x, y=y, padX=max(0,50-w)//2, padY=max(0,50-h)//2),
                         rawLines=lines, rawText=source, top=top, orderedText=native,
                         filteredText=a, acceptedSource=a, packetText=packet and packet["Source"],
                         translate=packet and packet["Translate"], retries=int(retry.exists()),
                         retryText=read(retry)["result"]["Text"] if retry.exists() else None,
                         reason=flags, status=info["Status"], candidate=info["ReviewCandidate"],
                         elapsedMs=info["elapsedMs"], replay=e, trial=trial))
    assert all(t["index"] >= 0 for t in trials), "Count misses before scoring this dataset"
    return dict(id=folder.name, file=Path(p["file"]).as_posix(), w=p["PixelWidth"], h=p["PixelHeight"],
                detect=p["detectMs"], ms=sum(r["elapsedMs"] for r in rows), rows=rows,
                base=baseline,
                order=pairs([t["index"] for t in trials]))


def summary(pages):
    rows = [r for p in pages for r in p["rows"]]
    gold = [r["trial"] for r in rows if r["trial"]]
    bases = [p["base"] for p in pages if p["base"]]
    steps = [s for b in bases for s in b["steps"]]
    def stats(v):
        return [round(statistics.median(v), 1), round(sorted(v)[math.ceil(len(v)*.95)-1], 1)] if v else []
    return dict(pages=len(pages), regions=len(rows), accepted=sum(bool(r["acceptedSource"]) for r in rows),
                kinds={k:[sum(bool(r["acceptedSource"]) for r in rows if r["kind"] == k),
                          sum(r["kind"] == k for r in rows)] for k in kinds},
                flags={f:sum(f in r["reason"] for r in rows) for f in sorted(set(
                    f for r in rows for f in r["reason"]))},
                warmOcr=stats([p["ms"] for p in pages if p["id"]!="en01"]),
                warmDetect=stats([p["detect"] for p in pages if p["id"]!="en01"]),
                baseline=len(bases), overflow=sum(b["overflow"] for b in bases),
                peak=max((b["peakMiB"] for b in bases), default=0),
                backend={k:sum(s["backend"]==k for s in steps) for k in {s["backend"] for s in steps}},
                stages=[round(sum(s[k] for s in steps)/1000,2) for k in ["maskMs","cleanMs"]]+
                       [round(sum(b["fitMs"] for b in bases)/1000,2)],
                order=[sum(p["order"][j] for p in pages) for j in (0,1)],
                lineOrder={k:[sum(t["lineOrder"][k][j] for t in gold) for j in range(3)] for k in ("A","D","E")},
                gold=len(gold), timings={k:round(statistics.median(t[k]["median"] for t in gold),1)
                                         for k in ("A","C","F") if gold},
                scores={k:[[sum(t["errors"][k][j] for t in gold),sum(len(norm(t["truth"],j)) for t in gold),
                            sum(t["errors"][k][j]==0 for t in gold)] for j in (0,1)]
                        for k in ("A","C","D","E","Es","F")})


pages = [collect(f.parent) for f in sorted(root.glob("*/page.json"))]
assert len(pages)==109 and sum(bool(p["order"][1]) for p in pages)==3
report = {lang:summary([p for p in pages if p["id"].startswith(lang)]) for lang in ("en","ja")}
(root/"metrics.json").write_text(json.dumps(report,indent=2),encoding="utf-8")
with (root/"regions.jsonl").open("w",encoding="utf-8") as out:
    for p in pages:
        for row in p["rows"]:
            print(json.dumps(row,ensure_ascii=False),file=out)
print(json.dumps(report))
template = Path(__file__).with_name("oneocr-report.html")
if template.exists():
    payload = json.dumps([pages, report],ensure_ascii=False,separators=(",",":")).replace("<","\\u003c")
    (root/"index.html").write_text(template.read_text(encoding="utf-8").replace("/*DATA*/",payload),encoding="utf-8")
