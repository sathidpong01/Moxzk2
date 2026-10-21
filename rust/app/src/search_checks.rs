//! Main-thread native search checks, retained as JSON for the independent Python oracle.
use anyhow::{Context, Result, ensure};
use moxzk_qt_text_spike::search::evaluate;
use serde_json::{Value, json};

fn check(records: &mut Vec<Value>, name: &str, request: Value) -> Result<Value> {
    let result = evaluate(&request).with_context(|| format!("search check {name}"))?;
    records.push(json!({"name":name,"request":request,"result":result,"error":false}));
    Ok(result)
}

fn reject(records: &mut Vec<Value>, name: &str, request: Value) -> Result<()> {
    let error = evaluate(&request)
        .err()
        .with_context(|| format!("search check {name} unexpectedly succeeded"))?;
    records.push(json!({"name":name,"request":request,"error":true,"message":error.to_string()}));
    Ok(())
}

fn item(html: &str) -> Value {
    json!({"object_id":"search-check", "text":html,"font_family":"Tahoma","font_size":20.0,
        "bold":false,"italic":false,"underline":false,"text_color":"#ff000000",
        "direction":0,"alignment":1,"line_spacing":1.2,"position":[0.0,0.0],
        "width":300.0,"rotation":0.0,"outline":false,"outline_width":1.0,
        "outline_color":"#ffffffff","selection_outlines":[],"font_manual":false})
}

pub fn run() -> Result<Value> {
    let mut records = Vec::new();
    let result = check(
        &mut records,
        "thai_literal",
        json!({"text":"ผม / ผม", "query":"ผม","replacement":"ฉัน"}),
    )?;
    ensure!(
        result["text"] == "ฉัน / ฉัน" && result["count"] == 2,
        "Thai literal replacement"
    );
    let result = check(
        &mut records,
        "english_case_whole_word",
        json!({"text":"cat CAT scatter cat_ cat2 2cat cat!", "query":"cat","whole_word":true}),
    )?;
    ensure!(
        result["matches"].as_array().context("matches")?.len() == 3,
        "case-insensitive whole words"
    );
    let result = check(
        &mut records,
        "match_case",
        json!({"text":"Cat cat CAT", "query":"cat","match_case":true}),
    )?;
    ensure!(
        result["matches"].as_array().context("matches")?.len() == 1
            && result["matches"][0]["start_utf16"] == 4,
        "case-sensitive literal"
    );
    let result = check(
        &mut records,
        "unicode_whole_word",
        json!({"text":"caté écat cat๓ cat_ cat\u{301}", "query":"cat","whole_word":true}),
    )?;
    ensure!(
        result["matches"].as_array().context("matches")?.len() == 1
            && result["matches"][0]["start_utf16"] == 20,
        "Python Unicode adjacency excludes combining marks"
    );
    let result = check(
        &mut records,
        "emoji_offsets",
        json!({"text":"😀cat 😀cat","query":"cat","replacement":"dog","nth":1}),
    )?;
    ensure!(
        result["matches"][0]["start_utf16"] == 2
            && result["matches"][1]["start_utf16"] == 8
            && result["text"] == "😀cat 😀dog",
        "UTF-16 emoji offsets"
    );
    for (name, replacement, expected) in [
        ("vscode_captures", "${who}:$2:$&:$$", "cat:12:cat12:$"),
        ("python_captures", r"\g<who>:\2:\g<0>", "cat:12:cat12"),
        ("replacement_newline", r"$1\n$2", "cat\n12"),
    ] {
        let result = check(
            &mut records,
            name,
            json!({"text":"cat12", "query":"(?P<who>cat)([0-9]+)","regex":true,"replacement":replacement}),
        )?;
        ensure!(result["text"] == expected, "capture expansion {name}");
    }
    for (name, source, expected) in [
        ("preserve_lower", "cat", "big dog"),
        ("preserve_upper", "CAT", "BIG DOG"),
        ("preserve_title", "Cat", "Big Dog"),
    ] {
        let result = check(
            &mut records,
            name,
            json!({"text":source,"query":"cat","replacement":"bIG dOG","preserve_case":true}),
        )?;
        ensure!(result["text"] == expected, "preserve case {name}");
    }
    let result = check(
        &mut records,
        "zero_length_skipped",
        json!({"text":"cat","query":"(?=cat)|$","regex":true,"replacement":"x"}),
    )?;
    ensure!(
        result["matches"].as_array().context("matches")?.is_empty()
            && result["count"] == 0
            && result["text"] == "cat",
        "zero-length search and replacement"
    );
    reject(
        &mut records,
        "invalid_regex",
        json!({"text":"cat","query":"(","regex":true}),
    )?;
    reject(
        &mut records,
        "invalid_group",
        json!({"text":"cat","query":"(cat)","regex":true,"replacement":"$2"}),
    )?;
    reject(
        &mut records,
        "invalid_group_without_hits",
        json!({"text":"dog","query":"(cat)","regex":true,"replacement":"${missing}"}),
    )?;
    reject(
        &mut records,
        "invalid_escape_without_hits",
        json!({"text":"dog","query":"cat","regex":true,"replacement":r"\q"}),
    )?;
    reject(
        &mut records,
        "bounded_regex_execution",
        json!({"text":format!("{}!", "a".repeat(10000)),"query":"(a|aa)+$","regex":true}),
    )?;

    let mut rich = item("<p>😀 <b>cat</b> / <i>cat</i> / cat</p>");
    rich["selection_outlines"] = json!([
        {"start":9,"end":12,"color":"#ffffffff","width":1.0,"type":"selection"},
        {"start":15,"end":18,"color":"#ffffffff","width":1.0,"type":"selection"}
    ]);
    let result = check(
        &mut records,
        "rich_italic_nth_and_outlines",
        json!({"item":rich,"query":"cat","replacement":"lion","nth":1}),
    )?;
    ensure!(
        result["plain_text"] == "😀 cat / cat / cat"
            && result["text"] == "😀 cat / lion / cat"
            && result["count"] == 1,
        "rich nth replacement"
    );
    let html = result["html"].as_str().context("rich HTML")?;
    ensure!(
        html.contains("font-style:italic") && html.contains(">lion</span>"),
        "replacement retains italic format"
    );
    ensure!(
        html.contains("font-weight:700") || html.contains("font-weight:600"),
        "unrelated bold format retained"
    );
    ensure!(
        result["selection_outlines"][0]["start"] == 9
            && result["selection_outlines"][0]["end"] == 13
            && result["selection_outlines"][1]["start"] == 16
            && result["selection_outlines"][1]["end"] == 19,
        "outline intervals follow UTF-16 replacement delta"
    );
    let result = check(
        &mut records,
        "plain_item_without_query",
        json!({"op":"plain","item":item("<p>😀 <i>cat</i></p>")}),
    )?;
    ensure!(
        result["plain_text"] == "😀 cat",
        "read-only rich plain text"
    );
    let wrapped = item("<p>hello<br/>world</p>");
    let result = check(
        &mut records,
        "wrapped_canonical_navigation",
        json!({"item":wrapped,"canonical_text":"helloworld","query":"world"}),
    )?;
    ensure!(
        result["matches"][0]["start_utf16"] == 5
            && result["matches"][0]["end_utf16"] == 10
            && result["matches"][0]["document_start_utf16"] == 6
            && result["matches"][0]["document_end_utf16"] == 11,
        "wrapped navigation maps document spans"
    );
    let result = check(
        &mut records,
        "wrapped_canonical_replacement",
        json!({"item":wrapped,"canonical_text":"helloworld","query":"world","replacement":"earth"}),
    )?;
    ensure!(
        result["text"] == "hello\nearth",
        "unmatched rich wrapping retained"
    );
    let result = check(
        &mut records,
        "wrapped_canonical_phrase",
        json!({"item":item("<p>hello<br/><br/>world</p>"),"canonical_text":"hello world","query":"hello world","replacement":"friend"}),
    )?;
    ensure!(
        result["text"] == "friend",
        "canonical phrase spans wrapped whitespace"
    );
    reject(
        &mut records,
        "canonical_content_mismatch",
        json!({"item":wrapped,"canonical_text":"hello moon","query":"hello"}),
    )?;
    Ok(json!({"cases":records,"count":records.len(),"passed":true}))
}
