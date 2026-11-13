# Selected-page translation queue

**13 November 2026:** the [Google-only migration](GOOGLE_API_MIGRATION.md) retains this interactive selected-page queue and its local context/history ownership. It does not use Google's asynchronous Batch API. See [Google verification](verification/google-api.md); earlier Ollama evidence does not validate real Google-account access.

The original per-frame queue was implemented 6 November 2026 and covered by [its historical verification](verification/batch-translation.md). On 8 November it was replaced with page-sized requests and optional rolling automatic context, following the owner’s requested plan.

Current behavior is specified in [PAGE_TRANSLATION.md](PAGE_TRANSLATION.md), with [current verification](verification/page-translation-context.md). Ordinary pages use one request, existing nonblank translations are reference-only, and complete page output plus memory share one Undo edit. Large pages stage bounded chunks. The existing page-selection, Stop/report/retry controls remain; source/output/order dependency changes require a new plan rather than silently continuing stale work.

Owner notes/model/language freeze for a run; automatic memory advances per accepted page when the saved switch is on. Off means no automatic-memory read/write, while retaining records and owner guidance. Mode changes stop unfinished translation. OCR/detection/Clean remain explicit separate operations.
