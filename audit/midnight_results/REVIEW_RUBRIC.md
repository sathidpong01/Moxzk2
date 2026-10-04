# Midnight review rubric (fixed before candidate review)

The unit is one detected block. Review source pixels and OCR together with final Thai. Assign at most one count per category per block, but a block can fail several categories.

- **meaning**: changed actor/recipient, polarity, tense, or important content; omitted or invented substantive information.
- **dialogue**: wrong speaker/addressee, inner thought treated as addressed speech, or an unsupported relationship/gender claim introduced by translation.
- **idiom**: figurative/cultural meaning mistranslated.
- **Thai**: meaning is recoverable but phrasing or register needs an edit to sound like natural comic dialogue.
- **continuity**: contradictory character voice/names/pronouns across nearby pages without a scene reason.
- **OCR/detection**: wrong/missing source text or wrong order from recognition/detection, tracked separately from translation faults.
- **ambiguous**: evidence is insufficient to choose a unique reading; do not manufacture a failure or definitive gold translation.

Critical failures = union of meaning/dialogue/idiom blocks. Needs-edit = union of critical/Thai/continuity blocks. These are reviewer judgments, not measured edits by the owner. No BLEU, no self-scoring by the generation model, and no claim that fluent Thai proves fidelity.

Evidence anchors observed before candidate generation:

- Midnight-03: narrator hoped to date the person they liked; that person now has a boyfriend. Do not turn the narrator into the person announcing the boyfriend or claim the narrator and that person dated.
- Midnight-03: 'I cried my heart out when I got home' is figurative crying, not literally removing a heart. OCR has 'WHEN 1 GOT SHOME'.
- Midnight-25: Ena broke up three months ago after a three-year relationship. The former partner was transferred and said long distance would not work; don't invent infidelity or change who was transferred.
- Midnight-25: 'Smooth talker, huh?' is a teasing remark; Thai should express that sense, not describe smooth physical speech.

Keep per-block evidence for any counted error. Compare the same source snapshot/settings and separately report run time, request count/retries, and uncertain cases. The sample has primarily English dialogue; this is not a Japanese-only quality benchmark.
