---
type: "query"
date: "2026-10-11T17:28:31.612182+00:00"
question: "Can Moxzk be reworked in Rust like PhotoCraft?"
contributor: "graphify"
outcome: "useful"
source_nodes: ["TextBlockItem", "StrokeRasterizer", "ProjectController", "PipelineEngine", "TranslationService"]
---

# Q: Can Moxzk be reworked in Rust like PhotoCraft?

## Answer

Expanded via graph vocabulary: canvas viewer rasterizer stroke pipeline translation storage project undo webtoon. Relevant nodes: TextBlockItem and StrokeRasterizer use Qt graphics; ProjectController persists projects; PipelineEngine and TranslationService provide headless data interfaces. Current source verification: ImageViewer uses QGraphicsView; text uses QGraphicsTextItem; project_state_v2 uses SQLite and MessagePack; LaMa invokes ONNX Runtime or PyTorch; OllamaTranslation calls a separate Ollama service. Rust migration is feasible; recommend profiling first, then selective native modules via PyO3, retaining current UI and project compatibility. Full Rust UI needs replacement of Qt editing, Thai text layout, history, Webtoon flow and persistence; no performance gain has been measured.

## Outcome

- Signal: useful

## Source Nodes

- TextBlockItem
- StrokeRasterizer
- ProjectController
- PipelineEngine
- TranslationService