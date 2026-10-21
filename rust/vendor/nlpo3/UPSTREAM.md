# Native NewMM compatibility source

Upstream: https://github.com/PyThaiNLP/nlpo3
Revision: `9bff20474835789e4bbf054c4f17cb7daa54cc3a` (main, 4 April 2026).
This is unreleased2.0 source, not the published1.4 crate. `LICENSE` is Apache2.0;
retain upstream copyright headers and this notice with source distribution.
The downloaded18 source/manifest/license/readme files total124,375 bytes.

Local modifications:

- Keep the native dictionary tokenizer library; remove the cdylib target,
  benchmarks/dev dependencies and optional neural Deepcut dependency/module from
  the build manifest. No Python/Node binding, neural model or dictionary download
  enters the runtime. `Cargo.upstream.toml` preserves the original manifest.
- `newmm.rs`: use installed PyThaiNLP5.3.7 NONTHAI alternative priority, Unicode
  decimal digits and non-Thai fallback; propagate fallible cluster initialization.
- `tcc_rules.rs` and `tcc_tokenizer.rs`: preserve actual PyThaiNLP5.3.7 `tcc_p`
  alternative order, optional consonant groups and zero-width lookahead. The two
  lookahead prefixes end at a deterministic character; a named empty capture
  records that boundary before the optional suffix. Check the following character
  without consuming it, including Python's final-newline `$` behavior.

The graph/trie/Unicode-string implementation remains upstream. Original versions
of the three changed algorithm files remain under `upstream-originals/` for diff
review. Rules derive from the Apache2.0 PyThaiNLP Project implementation, credits
Theeramunkong et al., Jakkrit TeCho, Wittawat Jitkrittum and Korakot Chaovavanich;
upstream Rust credits Thanathip Suntorntip and the PyThaiNLP Project.

The separately embedded `qt-text/assets/thai/words_th.txt` is the exact installed
PyThaiNLP5.3.7 dictionary. Its corpus license explicitly assigns CC0-1.0 to this
word list; the copied corpus license and SHA256 appear next to the asset. Dictionary
data is not executable Python. Acceptance is exact token/cluster comparison with
the source oracle, not an assumption from the shared NewMM name.
