"""Create the offline 0-OCR.1 comparison after running the read and accept checks."""
from pathlib import Path
from base64 import b64encode
from collections import Counter
import hashlib
import json
import unicodedata

root = Path("artifacts/comic-translate")
out = root / "oneocr-2"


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

truth = {"en03-3":"HUH?!","en11-3":"HUH?!","en11-5":"HAH?!","en05-9":"I TOLD YA\nTO SHUT\nIT!",
         "en05-13":"SOOOO\nBOOOOO\nOOORED.","ja38-7":"へへ"}
pages = []
counts = Counter()
metrics = {}
for path in sorted(out.glob("??[0-9][0-9]/page.json")):
    folder = path.parent
    key = folder.name
    baseline = root/"oneocr-1"/key
    old, new = load(baseline/"page.json"), load(path)
    prior, accepted = load(baseline/"accepted.json"), load(folder/"accepted.json")
    file = Path(new["file"])
    assert new["file"] == old["file"] and hashlib.sha256(file.read_bytes()).hexdigest() == fixtures[file.as_posix()]
    packet = {p["Id"]:p["Source"] for p in accepted["packet"]}
    original = {p["Id"]:p["Source"] for p in new["packet"]}
    page = dict(id=key,file=file.as_posix(),rows=[])
    variants = 0
    for i, (a,b,c,d,info) in enumerate(zip(old["regions"],new["regions"],accepted["regions"],prior["regions"],new["reads"],strict=True)):
        rid = f"{key}-{i+1}"
        raw = load(folder/f"{i}.json")
        assert identity(a) == identity(b) == identity(c) == identity(d) and b["Id"] == c["Id"],rid
        assert a["Source"] == b["Source"] == original.get(b["Id"],""),rid
        col, alt, mode = info["ColumnAlternative"], info["RetryAlternative"], info["retryMode"]
        assert col == old["reads"][i]["ColumnAlternative"] and d["Source"] == (col or b["Source"]),rid
        assert c["Source"] == (alt or d["Source"]) == packet.get(b["Id"],""),rid
        assert (folder/f"{i}.png").read_bytes() == (baseline/f"{i}.png").read_bytes(),rid
        assert raw["lines"] == load(baseline/f"{i}.json")["lines"],rid
        counts[key[:2]] += 1
        counts["existingRetries"] += int((baseline/f"{i}-retry.json").exists())
        assert int((folder/f"{i}-retry.json").exists()) == int((baseline/f"{i}-retry.json").exists())+bool(mode)
        second = {}
        if mode:
            second = load(folder/f"{i}-retry.json")["result"]
            counts[key[:2]+"Retry"] += 1
            counts[mode] += 1
        if alt:
            assert mode and not col and alt == second["Text"]
            counts[key[:2]+"Offer"] += 1
            metrics[rid] = [errors(truth[rid],d["Source"]),errors(truth[rid],alt)]
        counts["columns"] += bool(col)
        variants += bool(alt or col)
        page["rows"].append(dict(id=rid,before=d["Source"],auto=b["Source"],after=c["Source"],col=bool(col),
                                 mode=mode,offer=bool(alt),candidate=second.get("Text"),score=second.get("AverageConfidence"),
                                 first=raw["result"]["AverageConfidence"],truth=truth.get(rid),img=photo(folder/f"{i}.png"),
                                 retry=photo(folder/f"{i}-retry.png") if mode else None))
    assert variants == accepted["accepted"]
    pages.append(page)
assert len(pages)==len(fixtures)==109 and counts["en"]+counts["ja"]==917
stats = dict(counts=counts, errors=metrics, pages=len(pages), suggested=len(metrics))
print(stats)
(out/"comparison.json").write_text(json.dumps(stats,indent=2),encoding="utf8")
ui = [photo(out/"ui"/f"{k}.png") for k in ("original","expanded","guided")]
template = Path(__file__).with_suffix(".html")
if template.exists():
    data = json.dumps([pages,stats,ui],ensure_ascii=False,separators=(",",":")).replace("<","\\u003c")
    (out/"index.html").write_text(template.read_text(encoding="utf8").replace("/*ROWS*/",data),encoding="utf8")
