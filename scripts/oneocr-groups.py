"""Create the offline 0-OCR.3 comparison after running the read and accept checks."""
from pathlib import Path
from base64 import b64encode
from collections import Counter
import hashlib
import json


root = Path("artifacts/comic-translate")
out = root / "oneocr-3"


def load(path):
    return json.loads(path.read_bytes())


def photo(path):
    return "data:image/png;base64," + b64encode(path.read_bytes()).decode()


def identity(region):
    return [region.get(k) for k in ("X", "Y", "Width", "Height", "Kind", "Balloon", "TextShape")]


fixtures = {}
for line in (root / "0/fixtures.sha256").read_text(encoding="utf8").splitlines():
    digest, file = line.split("  ", 1)
    fixtures[file] = digest

pages = []
counts = Counter()
metrics = {}
for path in sorted(out.glob("??[0-9][0-9]/page.json")):
    folder = path.parent
    key = folder.name
    baseline = root/"oneocr-2"/key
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
        old_info = old["reads"][i]
        assert alt == old_info["RetryAlternative"] and mode == old_info["retryMode"],rid
        assert not old_info["ColumnAlternative"] or col == old_info["ColumnAlternative"],rid
        before = d["Source"]
        after = c["Source"]
        assert before == (old_info["ColumnAlternative"] or alt or a["Source"]),rid
        assert after == (col or alt or b["Source"]) == packet.get(b["Id"],""),rid
        assert (folder/f"{i}.png").read_bytes() == (baseline/f"{i}.png").read_bytes(),rid
        assert raw["lines"] == load(baseline/f"{i}.json")["lines"],rid
        assert (folder/f"{i}-retry.json").exists() == (baseline/f"{i}-retry.json").exists(),rid
        lang = key[:2]
        counts[lang] += 1
        counts[lang+"Retries"] += (folder/f"{i}-retry.json").exists()
        counts[lang+"Old"] += bool(old_info["ColumnAlternative"] or alt)
        variants += bool(alt or col)
        kind = "same"
        if before != after:
            assert lang == "ja" and col and raw["result"]["ColumnAlternative"] == after,rid
            if sorted(before.splitlines()) == sorted(after.splitlines()):
                kind = "order"
            elif before.replace("\n","") == after.replace("\n",""):
                kind = "join"
            else:
                assert before in after,rid
                kind = "restore"
            metrics[rid] = dict(kind=kind,before=before,after=after)
            counts[kind] += 1
        if lang == "ja":
            boxes = [dict(text=l["Text"],box=l["Bounds"],score=min(l["Confidences"] or [0])) for l in raw["lines"]]
            page["rows"].append(dict(id=rid,before=before,auto=b["Source"],after=after,kind=kind,
                                     old=bool(old_info["ColumnAlternative"] or alt),boxes=boxes,img=photo(folder/f"{i}.png")))
    assert variants == accepted["accepted"]
    if page["rows"]:
        pages.append(page)
assert len(pages)==78 and len(fixtures)==109 and counts["en"]==341 and counts["ja"]==576
stats = dict(counts=counts, changes=metrics, pages=len(pages), suggested=len(metrics))
print(stats)
(out/"comparison.json").write_text(json.dumps(stats,indent=2,ensure_ascii=False),encoding="utf8")
ui = [photo(out/"group"/f"{k}.png") for k in ("original","expanded","guided")]
template = Path(__file__).with_suffix(".html")
data = json.dumps([pages,stats,ui],ensure_ascii=False,separators=(",",":")).replace("<","\\u003c")
(out/"index.html").write_text(template.read_text(encoding="utf8").replace("/*ROWS*/",data),encoding="utf8")
