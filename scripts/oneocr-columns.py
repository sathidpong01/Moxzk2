"""Create the offline 0-OCR.1 comparison after running the read and accept checks."""
from pathlib import Path
from base64 import b64encode
from collections import Counter
import hashlib
import json
import unicodedata

root = Path("artifacts/comic-translate")
out = root / "oneocr-1"


def load(path):
    return json.loads(path.read_bytes())


def photo(path):
    return "data:image/png;base64," + b64encode(path.read_bytes()).decode()


def errors(a, b):
    a, b = ("".join(unicodedata.normalize("NFC", text).split()) for text in (a, b))
    prev = list(range(len(b) + 1))
    for i, c in enumerate(a, 1):
        row = [i]
        for j, d in enumerate(b, 1):
            row.append(min(row[-1] + 1, prev[j] + 1, prev[j-1] + int(c != d)))
        prev = row
    return prev[-1]


def identity(region):
    return [region.get(k) for k in ("X", "Y", "Width", "Height", "Kind", "Balloon", "TextShape")]


fixtures = {}
for line in (root / "0/fixtures.sha256").read_text(encoding="utf8").splitlines():
    digest, file = line.split("  ", 1)
    fixtures[file] = digest

before_rows = {r["referenceId"]:r for r in map(json.loads,
               (root/"oneocr/regions.jsonl").read_text(encoding="utf8").splitlines())}
pages = []
counts = Counter()
metrics = {}
for path in sorted(out.glob("??[0-9][0-9]/page.json")):
    folder = path.parent
    key = folder.name
    baseline = root/"oneocr"/key
    old, new, accepted = load(baseline/"page.json"), load(path), load(folder/"accepted.json")
    file = Path(new["file"])
    assert new["file"] == old["file"] and hashlib.sha256(file.read_bytes()).hexdigest() == fixtures[file.as_posix()]
    packet = {p["Id"]:p["Source"] for p in accepted["packet"]}
    original = {p["Id"]:p["Source"] for p in new["packet"]}
    page = dict(id=key,file=file.as_posix(),rows=[])
    variants = 0
    for i, (a,b,c,info) in enumerate(zip(old["regions"],new["regions"],accepted["regions"],new["reads"],strict=True)):
        rid = f"{key}-{i+1}"
        prior = before_rows[rid]
        raw = load(folder/f"{i}.json")
        assert identity(a) == identity(b) == identity(c) and b["Id"] == c["Id"],rid
        assert a["Source"] == b["Source"] == original.get(b["Id"],"") == prior["acceptedSource"],rid
        assert c["Source"] == (info["ColumnAlternative"] or b["Source"]) == packet.get(b["Id"],""),rid
        assert (folder/f"{i}.png").read_bytes() == (baseline/f"{i}.png").read_bytes(),rid
        assert raw["lines"] == prior["rawLines"],rid
        assert int((folder/f"{i}-retry.json").exists()) == prior["retries"],rid
        counts[key[:2]] += 1
        counts["retries"] += prior["retries"]
        added = []
        truth = (prior["diagnostic"] or prior["trial"] or {}).get("truth")
        if info["ColumnAlternative"]:
            variants += 1
            assert truth and b["Source"] in c["Source"] and raw["result"]["ColumnAlternative"] == c["Source"]
            for l in raw["lines"]:
                if l["Text"] not in b["Source"].splitlines():
                    added.append(dict(text=l["Text"],score=min(l["Confidences"]),box=l["Bounds"]))
            assert added and all(l["score"] >= .85 for l in added)
            counts["extra"] += len(added)
            metrics[rid] = [errors(truth,a["Source"]), errors(truth,c["Source"])]
        page["rows"].append(dict(id=rid, before=a["Source"], auto=b["Source"], after=c["Source"],
                                 bounds=prior["bounds"], kind=prior["kind"], truth=truth,
                                 raw=prior["rawText"], reason=prior["reason"], extra=added,
                                 transform=prior["cropTransform"], img=photo(folder/f"{i}.png")))
    assert variants == accepted["accepted"]
    pages.append(page)
assert len(pages)==len(fixtures)==109 and counts["en"]+counts["ja"]==len(before_rows)==917
stats = dict(counts=counts, errors=metrics, pages=len(pages), suggested=len(metrics),
             improved=sum(x>y for x,y in metrics.values()), worse=sum(x<y for x,y in metrics.values()),
             exact=sum(y==0 for x,y in metrics.values()))
print(stats)
(out/"comparison.json").write_text(json.dumps(stats,indent=2),encoding="utf8")
ui = [photo(out/"ui"/f"{k}.png") for k in ("original","expanded")]
template = Path(__file__).with_suffix(".html")
if template.exists():
    data = json.dumps([pages,stats,ui],ensure_ascii=False,separators=(",",":")).replace("<","\\u003c")
    (out/"index.html").write_text(template.read_text(encoding="utf8").replace("/*ROWS*/",data),encoding="utf8")
