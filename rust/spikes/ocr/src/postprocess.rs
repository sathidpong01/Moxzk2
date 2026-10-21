//! Character mapping follows installed jaconv h2z (MIT); filters match the current Moxzk mobile engine.
fn h2z(text: &str) -> String {
    let mut text = text.to_owned();
    text = text.replace("ｶﾞ", "ガ");
    text = text.replace("ｷﾞ", "ギ");
    text = text.replace("ｸﾞ", "グ");
    text = text.replace("ｹﾞ", "ゲ");
    text = text.replace("ｺﾞ", "ゴ");
    text = text.replace("ｻﾞ", "ザ");
    text = text.replace("ｼﾞ", "ジ");
    text = text.replace("ｽﾞ", "ズ");
    text = text.replace("ｾﾞ", "ゼ");
    text = text.replace("ｿﾞ", "ゾ");
    text = text.replace("ﾀﾞ", "ダ");
    text = text.replace("ﾁﾞ", "ヂ");
    text = text.replace("ﾂﾞ", "ヅ");
    text = text.replace("ﾃﾞ", "デ");
    text = text.replace("ﾄﾞ", "ド");
    text = text.replace("ﾊﾞ", "バ");
    text = text.replace("ﾋﾞ", "ビ");
    text = text.replace("ﾌﾞ", "ブ");
    text = text.replace("ﾍﾞ", "ベ");
    text = text.replace("ﾎﾞ", "ボ");
    text = text.replace("ﾊﾟ", "パ");
    text = text.replace("ﾋﾟ", "ピ");
    text = text.replace("ﾌﾟ", "プ");
    text = text.replace("ﾍﾟ", "ペ");
    text = text.replace("ﾎﾟ", "ポ");
    text = text.replace("ｳﾞ", "ヴ");
    text.chars()
        .map(|c| match c {
            '\u{30ee}' => '\u{30ee}',
            '\u{30f0}' => '\u{30f0}',
            '\u{30f1}' => '\u{30f1}',
            '\u{30f5}' => '\u{30f5}',
            '\u{30f6}' => '\u{30f6}',
            '\u{30fd}' => '\u{30fd}',
            '\u{30fe}' => '\u{30fe}',
            '\u{ff61}' => '\u{3002}',
            '\u{ff62}' => '\u{300c}',
            '\u{ff63}' => '\u{300d}',
            '\u{ff64}' => '\u{3001}',
            '\u{ff65}' => '\u{30fb}',
            '\u{ff66}' => '\u{30f2}',
            '\u{ff67}' => '\u{30a1}',
            '\u{ff68}' => '\u{30a3}',
            '\u{ff69}' => '\u{30a5}',
            '\u{ff6a}' => '\u{30a7}',
            '\u{ff6b}' => '\u{30a9}',
            '\u{ff6c}' => '\u{30e3}',
            '\u{ff6d}' => '\u{30e5}',
            '\u{ff6e}' => '\u{30e7}',
            '\u{ff6f}' => '\u{30c3}',
            '\u{ff70}' => '\u{30fc}',
            '\u{ff71}' => '\u{30a2}',
            '\u{ff72}' => '\u{30a4}',
            '\u{ff73}' => '\u{30a6}',
            '\u{ff74}' => '\u{30a8}',
            '\u{ff75}' => '\u{30aa}',
            '\u{ff76}' => '\u{30ab}',
            '\u{ff77}' => '\u{30ad}',
            '\u{ff78}' => '\u{30af}',
            '\u{ff79}' => '\u{30b1}',
            '\u{ff7a}' => '\u{30b3}',
            '\u{ff7b}' => '\u{30b5}',
            '\u{ff7c}' => '\u{30b7}',
            '\u{ff7d}' => '\u{30b9}',
            '\u{ff7e}' => '\u{30bb}',
            '\u{ff7f}' => '\u{30bd}',
            '\u{ff80}' => '\u{30bf}',
            '\u{ff81}' => '\u{30c1}',
            '\u{ff82}' => '\u{30c4}',
            '\u{ff83}' => '\u{30c6}',
            '\u{ff84}' => '\u{30c8}',
            '\u{ff85}' => '\u{30ca}',
            '\u{ff86}' => '\u{30cb}',
            '\u{ff87}' => '\u{30cc}',
            '\u{ff88}' => '\u{30cd}',
            '\u{ff89}' => '\u{30ce}',
            '\u{ff8a}' => '\u{30cf}',
            '\u{ff8b}' => '\u{30d2}',
            '\u{ff8c}' => '\u{30d5}',
            '\u{ff8d}' => '\u{30d8}',
            '\u{ff8e}' => '\u{30db}',
            '\u{ff8f}' => '\u{30de}',
            '\u{ff90}' => '\u{30df}',
            '\u{ff91}' => '\u{30e0}',
            '\u{ff92}' => '\u{30e1}',
            '\u{ff93}' => '\u{30e2}',
            '\u{ff94}' => '\u{30e4}',
            '\u{ff95}' => '\u{30e6}',
            '\u{ff96}' => '\u{30e8}',
            '\u{ff97}' => '\u{30e9}',
            '\u{ff98}' => '\u{30ea}',
            '\u{ff99}' => '\u{30eb}',
            '\u{ff9a}' => '\u{30ec}',
            '\u{ff9b}' => '\u{30ed}',
            '\u{ff9c}' => '\u{30ef}',
            '\u{ff9d}' => '\u{30f3}',
            ' '..='~' => char::from_u32(c as u32 + 0xfee0).unwrap_or(c),
            _ => c,
        })
        .collect()
}

fn runs(
    text: &str,
    accepts: impl Fn(char) -> bool,
    minimum: usize,
    replacement: impl Fn(usize) -> String,
) -> String {
    let mut result = String::new();
    let mut run = String::new();
    for c in text.chars() {
        if accepts(c) {
            run.push(c);
        } else {
            let count = run.chars().count();
            if count >= minimum {
                result.push_str(&replacement(count));
            } else {
                result.push_str(&run);
            }
            run.clear();
            result.push(c);
        }
    }
    if run.chars().count() >= minimum {
        result.push_str(&replacement(run.chars().count()));
    } else {
        result.push_str(&run);
    }
    result
}
const SEPARATORS: &str = "-‐‑‒–—―ーｰ─━~〜～…‥・･.。,、，·•";
pub(super) fn process(text: &str) -> String {
    // Python str.split additionally classifies U+001C..U+001F as whitespace.
    let text: String = text
        .chars()
        .filter(|c| !c.is_whitespace() && !('\u{1c}'..='\u{1f}').contains(c))
        .collect();
    let text = text.replace("ÃƒÂ¢Ã¢â€šÂ¬Ã‚Â¦", "...");
    let text = runs(
        &text,
        |c| "ÃƒÂ£Ã†â€™Ã‚Â».".contains(c),
        2,
        |n| ".".repeat(n),
    );
    let text = h2z(&text);
    let text = runs(&text, |c| SEPARATORS.contains(c), 8, |_| String::new());
    let count = text.chars().count();
    let punctuation = ".．・･。,…ー—-~〜「」『』（）()［］[]!?！？";
    let dots = ".．・･。,…";
    if count >= 12
        && text.chars().all(|c| punctuation.contains(c))
        && text.chars().filter(|&c| dots.contains(c)).count() as f64 / count as f64 >= 0.85
    {
        return String::new();
    }
    if count >= 8 && text.chars().all(|c| SEPARATORS.contains(c)) {
        return String::new();
    }
    if count >= 12 {
        let chars: Vec<_> = text.chars().collect();
        let mut index = 0;
        while index < chars.len() {
            let mut end = index + 1;
            while end < chars.len() && chars[end] == chars[index] {
                end += 1;
            }
            if ('ぁ'..='ゖ').contains(&chars[index]) || ('ァ'..='ヺ').contains(&chars[index]) {
                let length = end - index;
                // Python re.search only considers the first kana run of at least eight.
                if length >= 8 {
                    if length >= 16 || length as f64 / count as f64 >= 0.5 {
                        return String::new();
                    }
                    break;
                }
            }
            index = end;
        }
    }
    let mut result = String::new();
    let mut previous = '\0';
    let mut repeated = 0;
    for c in text.chars() {
        if c == previous {
            repeated += 1;
        } else {
            previous = c;
            repeated = 1;
        }
        if !".．・･".contains(c) || repeated <= 3 {
            result.push(c);
        }
    }
    result
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn independent_python_filter_golden_matches() -> anyhow::Result<()> {
        let cases: serde_json::Value =
            serde_json::from_str(include_str!("../tests/postprocess-golden.json"))?;
        for case in cases
            .as_array()
            .ok_or_else(|| anyhow::anyhow!("golden array"))?
        {
            let input = case["input"]
                .as_str()
                .ok_or_else(|| anyhow::anyhow!("golden input"))?;
            let expected = case["expected"]
                .as_str()
                .ok_or_else(|| anyhow::anyhow!("golden expected"))?;
            assert_eq!(process(input), expected, "input: {input:?}");
        }
        Ok(())
    }
    #[test]
    fn conversion_preserves_legacy_rules_and_rejects_pathological_loops() {
        assert_eq!(process(" ab12 ｶﾞﾊﾟ "), "ａｂ１２ガパ");
        assert_eq!(process("こんにちは"), "こんにちは");
        assert_eq!(process("ああああああああああああ"), "");
        assert_eq!(process("日本語--------です"), "日本語－－－－－－－－です");
        assert_eq!(process("日本語・・・・・・・・です"), "日本語です");
    }
}
