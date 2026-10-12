#
> Scope ล่าสุดอยู่ใน [USAGE_SCOPE.md](USAGE_SCOPE.md): PDF/PSD/formats อื่นไม่เป็น requirement ของ Rust รุ่นแรก; เก็บภาพ/ZIP, AI translation และ mxpr. รายงานนี้เป็น source catalog ของแอปเดิม ใช้ retained rows ตาม scope ล่าสุด.
 Callable inventory ของ source เดิม

Baseline `c1701f1f40d13ac8c3c38929bcdfb01de5e73fc5` • 2026-10-12

ตรวจ 373/373 tracked Python files; พบ 3992 named function/method definitions (production 3551, รวม vendor helpers).

นี่คือทะเบียน static AST เพื่อกันฟังก์ชันตกหล่น ไม่ใช่การยืนยันว่าทุกฟังก์ชันถูกเรียกหรือทำงานสมบูรณ์; อ่านพฤติกรรมและ acceptance cases ในรายงานประกอบ CSV เปิดใน Excel ได้ JSON มี docstring, imports, lexical call hints และ hash ต่อไฟล์

## ขอบเขตและการติดตาม

- รวม nested functions/methods, async และ abstract methods; ไม่รวม lambdas, generated methods, `.spec`, `.ps1`, `.iss`, resource catalogs.
- `planned_disposition` เป็น routing เบื้องต้น: ต้องยืนยัน reachability/พฤติกรรมก่อนย้ายหรือลบ; ไม่มีข้อเสนอพอร์ต vendor widget ทุกตัว.
- `webtoon_reference=true` ในไฟล์ผสมหมายถึงต้องแยกสาขา Webtoon ออก ไม่ใช่ลบทั้ง function.
- ก่อนปิดงานแต่ละกลุ่ม เติม implementation symbol, acceptance test ID และ observed result ในทะเบียนฉบับติดตาม; การมีชื่อครบยังไม่ใช่ parity.

| Group | Definitions |
|---|---:|
| application-ui | 673 |
| audit | 22 |
| canvas | 159 |
| document-storage | 94 |
| image-kernel | 37 |
| import-save-export | 224 |
| job-pipeline | 98 |
| mixed-webtoon | 20 |
| qt-widgets | 817 |
| regression | 419 |
| runtime-utils | 131 |
| settings | 106 |
| startup-windows | 21 |
| text-layout | 147 |
| translation-story | 122 |
| undo-commands | 104 |
| vision-models | 547 |
| webtoon | 251 |

## ดัชนีรายไฟล์

| Source | Lines | Named definitions |
|---|---:|---:|
| [app/__init__.py](../../app/__init__.py) | 1 | 0 |
| [app/catalog.py](../../app/catalog.py) | 58 | 3 |
| [app/controllers/batch_report.py](../../app/controllers/batch_report.py) | 532 | 23 |
| [app/controllers/image.py](../../app/controllers/image.py) | 1391 | 54 |
| [app/controllers/layers.py](../../app/controllers/layers.py) | 184 | 18 |
| [app/controllers/manual_workflow.py](../../app/controllers/manual_workflow.py) | 1026 | 41 |
| [app/controllers/ocr_review.py](../../app/controllers/ocr_review.py) | 272 | 20 |
| [app/controllers/projects.py](../../app/controllers/projects.py) | 1626 | 89 |
| [app/controllers/psd_exporter.py](../../app/controllers/psd_exporter.py) | 991 | 37 |
| [app/controllers/psd_importer.py](../../app/controllers/psd_importer.py) | 1079 | 66 |
| [app/controllers/psd_support.py](../../app/controllers/psd_support.py) | 40 | 3 |
| [app/controllers/rect_item.py](../../app/controllers/rect_item.py) | 144 | 9 |
| [app/controllers/search_replace.py](../../app/controllers/search_replace.py) | 1317 | 51 |
| [app/controllers/shortcuts.py](../../app/controllers/shortcuts.py) | 152 | 15 |
| [app/controllers/task_runner.py](../../app/controllers/task_runner.py) | 169 | 13 |
| [app/controllers/text.py](../../app/controllers/text.py) | 1227 | 56 |
| [app/controllers/translation_rules.py](../../app/controllers/translation_rules.py) | 98 | 7 |
| [app/controllers/webtoons.py](../../app/controllers/webtoons.py) | 266 | 18 |
| [app/path_materialization.py](../../app/path_materialization.py) | 8 | 1 |
| [app/projects/page.py](../../app/projects/page.py) | 142 | 10 |
| [app/projects/parsers.py](../../app/projects/parsers.py) | 234 | 25 |
| [app/projects/project_state.py](../../app/projects/project_state.py) | 248 | 9 |
| [app/projects/project_state_v2.py](../../app/projects/project_state_v2.py) | 765 | 17 |
| [app/projects/session.py](../../app/projects/session.py) | 387 | 26 |
| [app/projects/storage.py](../../app/projects/storage.py) | 106 | 7 |
| [app/shortcuts.py](../../app/shortcuts.py) | 67 | 2 |
| [app/thread_worker.py](../../app/thread_worker.py) | 40 | 3 |
| [app/ui/__init__.py](../../app/ui/__init__.py) | 1 | 0 |
| [app/ui/canvas/canvas_context.py](../../app/ui/canvas/canvas_context.py) | 46 | 4 |
| [app/ui/canvas/drawing_manager.py](../../app/ui/canvas/drawing_manager.py) | 629 | 25 |
| [app/ui/canvas/event_handler.py](../../app/ui/canvas/event_handler.py) | 547 | 26 |
| [app/ui/canvas/image_viewer.py](../../app/ui/canvas/image_viewer.py) | 637 | 55 |
| [app/ui/canvas/interaction_manager.py](../../app/ui/canvas/interaction_manager.py) | 259 | 20 |
| [app/ui/canvas/rectangle.py](../../app/ui/canvas/rectangle.py) | 214 | 9 |
| [app/ui/canvas/rotate_cursor.py](../../app/ui/canvas/rotate_cursor.py) | 76 | 4 |
| [app/ui/canvas/save_renderer.py](../../app/ui/canvas/save_renderer.py) | 299 | 11 |
| [app/ui/canvas/stroke_data.py](../../app/ui/canvas/stroke_data.py) | 146 | 4 |
| [app/ui/canvas/stroke_rasterizer.py](../../app/ui/canvas/stroke_rasterizer.py) | 149 | 4 |
| [app/ui/canvas/text/metrics.py](../../app/ui/canvas/text/metrics.py) | 170 | 14 |
| [app/ui/canvas/text/text_item_properties.py](../../app/ui/canvas/text/text_item_properties.py) | 198 | 4 |
| [app/ui/canvas/text/vertical_layout.py](../../app/ui/canvas/text/vertical_layout.py) | 925 | 41 |
| [app/ui/canvas/text_item.py](../../app/ui/canvas/text_item.py) | 1007 | 47 |
| [app/ui/canvas/webtoons/coordinate_converter.py](../../app/ui/canvas/webtoons/coordinate_converter.py) | 404 | 10 |
| [app/ui/canvas/webtoons/image_loader.py](../../app/ui/canvas/webtoons/image_loader.py) | 800 | 30 |
| [app/ui/canvas/webtoons/scene_items/brush_stroke_manager.py](../../app/ui/canvas/webtoons/scene_items/brush_stroke_manager.py) | 438 | 13 |
| [app/ui/canvas/webtoons/scene_items/patch_manager.py](../../app/ui/canvas/webtoons/scene_items/patch_manager.py) | 113 | 6 |
| [app/ui/canvas/webtoons/scene_items/rectangle_manager.py](../../app/ui/canvas/webtoons/scene_items/rectangle_manager.py) | 342 | 16 |
| [app/ui/canvas/webtoons/scene_items/scene_item_manager.py](../../app/ui/canvas/webtoons/scene_items/scene_item_manager.py) | 300 | 14 |
| [app/ui/canvas/webtoons/scene_items/text_block_manager.py](../../app/ui/canvas/webtoons/scene_items/text_block_manager.py) | 540 | 15 |
| [app/ui/canvas/webtoons/scene_items/text_item_manager.py](../../app/ui/canvas/webtoons/scene_items/text_item_manager.py) | 645 | 25 |
| [app/ui/canvas/webtoons/webtoon_layout_manager.py](../../app/ui/canvas/webtoons/webtoon_layout_manager.py) | 377 | 20 |
| [app/ui/canvas/webtoons/webtoon_manager.py](../../app/ui/canvas/webtoons/webtoon_manager.py) | 329 | 35 |
| [app/ui/color_picker.py](../../app/ui/color_picker.py) | 384 | 26 |
| [app/ui/commands/base.py](../../app/ui/commands/base.py) | 304 | 14 |
| [app/ui/commands/box.py](../../app/ui/commands/box.py) | 314 | 29 |
| [app/ui/commands/brush.py](../../app/ui/commands/brush.py) | 176 | 15 |
| [app/ui/commands/image.py](../../app/ui/commands/image.py) | 147 | 9 |
| [app/ui/commands/inpaint.py](../../app/ui/commands/inpaint.py) | 144 | 8 |
| [app/ui/commands/search_replace.py](../../app/ui/commands/search_replace.py) | 54 | 4 |
| [app/ui/commands/text_edit.py](../../app/ui/commands/text_edit.py) | 23 | 4 |
| [app/ui/commands/textformat.py](../../app/ui/commands/textformat.py) | 118 | 13 |
| [app/ui/commands/translation.py](../../app/ui/commands/translation.py) | 102 | 9 |
| [app/ui/dayu_widgets/__init__.py](../../app/ui/dayu_widgets/__init__.py) | 150 | 0 |
| [app/ui/dayu_widgets/__version__.py](../../app/ui/dayu_widgets/__version__.py) | 7 | 0 |
| [app/ui/dayu_widgets/alert.py](../../app/ui/dayu_widgets/alert.py) | 157 | 14 |
| [app/ui/dayu_widgets/avatar.py](../../app/ui/dayu_widgets/avatar.py) | 130 | 12 |
| [app/ui/dayu_widgets/badge.py](../../app/ui/dayu_widgets/badge.py) | 175 | 13 |
| [app/ui/dayu_widgets/breadcrumb.py](../../app/ui/dayu_widgets/breadcrumb.py) | 85 | 3 |
| [app/ui/dayu_widgets/browser.py](../../app/ui/dayu_widgets/browser.py) | 606 | 51 |
| [app/ui/dayu_widgets/button_group.py](../../app/ui/dayu_widgets/button_group.py) | 287 | 30 |
| [app/ui/dayu_widgets/card.py](../../app/ui/dayu_widgets/card.py) | 155 | 7 |
| [app/ui/dayu_widgets/carousel.py](../../app/ui/dayu_widgets/carousel.py) | 133 | 10 |
| [app/ui/dayu_widgets/check_box.py](../../app/ui/dayu_widgets/check_box.py) | 30 | 1 |
| [app/ui/dayu_widgets/clickable_card.py](../../app/ui/dayu_widgets/clickable_card.py) | 318 | 18 |
| [app/ui/dayu_widgets/collapse.py](../../app/ui/dayu_widgets/collapse.py) | 225 | 22 |
| [app/ui/dayu_widgets/color_palette.py](../../app/ui/dayu_widgets/color_palette.py) | 127 | 6 |
| [app/ui/dayu_widgets/combo_box.py](../../app/ui/dayu_widgets/combo_box.py) | 363 | 41 |
| [app/ui/dayu_widgets/completer.py](../../app/ui/dayu_widgets/completer.py) | 100 | 12 |
| [app/ui/dayu_widgets/db_path_buttons.py](../../app/ui/dayu_widgets/db_path_buttons.py) | 210 | 18 |
| [app/ui/dayu_widgets/divider.py](../../app/ui/dayu_widgets/divider.py) | 120 | 7 |
| [app/ui/dayu_widgets/dock_widget.py](../../app/ui/dayu_widgets/dock_widget.py) | 25 | 1 |
| [app/ui/dayu_widgets/drawer.py](../../app/ui/dayu_widgets/drawer.py) | 203 | 15 |
| [app/ui/dayu_widgets/expanding_text_edit.py](../../app/ui/dayu_widgets/expanding_text_edit.py) | 204 | 23 |
| [app/ui/dayu_widgets/field_mixin.py](../../app/ui/dayu_widgets/field_mixin.py) | 129 | 10 |
| [app/ui/dayu_widgets/flow_layout.py](../../app/ui/dayu_widgets/flow_layout.py) | 130 | 15 |
| [app/ui/dayu_widgets/form.py](../../app/ui/dayu_widgets/form.py) | 53 | 6 |
| [app/ui/dayu_widgets/header_view.py](../../app/ui/dayu_widgets/header_view.py) | 132 | 9 |
| [app/ui/dayu_widgets/item_model.py](../../app/ui/dayu_widgets/item_model.py) | 323 | 23 |
| [app/ui/dayu_widgets/item_view.py](../../app/ui/dayu_widgets/item_view.py) | 419 | 34 |
| [app/ui/dayu_widgets/item_view_full_set.py](../../app/ui/dayu_widgets/item_view_full_set.py) | 162 | 13 |
| [app/ui/dayu_widgets/item_view_set.py](../../app/ui/dayu_widgets/item_view_set.py) | 96 | 7 |
| [app/ui/dayu_widgets/label.py](../../app/ui/dayu_widgets/label.py) | 259 | 39 |
| [app/ui/dayu_widgets/line_edit.py](../../app/ui/dayu_widgets/line_edit.py) | 251 | 25 |
| [app/ui/dayu_widgets/line_tab_widget.py](../../app/ui/dayu_widgets/line_tab_widget.py) | 138 | 12 |
| [app/ui/dayu_widgets/loading.py](../../app/ui/dayu_widgets/loading.py) | 145 | 13 |
| [app/ui/dayu_widgets/menu.py](../../app/ui/dayu_widgets/menu.py) | 622 | 45 |
| [app/ui/dayu_widgets/menu_tab_widget.py](../../app/ui/dayu_widgets/menu_tab_widget.py) | 142 | 13 |
| [app/ui/dayu_widgets/message.py](../../app/ui/dayu_widgets/message.py) | 227 | 11 |
| [app/ui/dayu_widgets/mixin.py](../../app/ui/dayu_widgets/mixin.py) | 221 | 19 |
| [app/ui/dayu_widgets/page.py](../../app/ui/dayu_widgets/page.py) | 138 | 5 |
| [app/ui/dayu_widgets/popup.py](../../app/ui/dayu_widgets/popup.py) | 120 | 18 |
| [app/ui/dayu_widgets/progress_bar.py](../../app/ui/dayu_widgets/progress_bar.py) | 95 | 8 |
| [app/ui/dayu_widgets/progress_circle.py](../../app/ui/dayu_widgets/progress_circle.py) | 153 | 8 |
| [app/ui/dayu_widgets/push_button.py](../../app/ui/dayu_widgets/push_button.py) | 139 | 14 |
| [app/ui/dayu_widgets/qt/__init__.py](../../app/ui/dayu_widgets/qt/__init__.py) | 103 | 6 |
| [app/ui/dayu_widgets/radio_button.py](../../app/ui/dayu_widgets/radio_button.py) | 30 | 1 |
| [app/ui/dayu_widgets/slider.py](../../app/ui/dayu_widgets/slider.py) | 37 | 3 |
| [app/ui/dayu_widgets/spin_box.py](../../app/ui/dayu_widgets/spin_box.py) | 315 | 40 |
| [app/ui/dayu_widgets/splitter.py](../../app/ui/dayu_widgets/splitter.py) | 97 | 4 |
| [app/ui/dayu_widgets/stacked_widget.py](../../app/ui/dayu_widgets/stacked_widget.py) | 30 | 2 |
| [app/ui/dayu_widgets/switch.py](../../app/ui/dayu_widgets/switch.py) | 88 | 9 |
| [app/ui/dayu_widgets/tab_widget.py](../../app/ui/dayu_widgets/tab_widget.py) | 51 | 4 |
| [app/ui/dayu_widgets/text_edit.py](../../app/ui/dayu_widgets/text_edit.py) | 47 | 5 |
| [app/ui/dayu_widgets/theme.py](../../app/ui/dayu_widgets/theme.py) | 372 | 14 |
| [app/ui/dayu_widgets/toast.py](../../app/ui/dayu_widgets/toast.py) | 189 | 11 |
| [app/ui/dayu_widgets/tool_button.py](../../app/ui/dayu_widgets/tool_button.py) | 155 | 19 |
| [app/ui/dayu_widgets/utils.py](../../app/ui/dayu_widgets/utils.py) | 566 | 48 |
| [app/ui/emotion_font_dialog.py](../../app/ui/emotion_font_dialog.py) | 52 | 2 |
| [app/ui/export_chapters_dialog.py](../../app/ui/export_chapters_dialog.py) | 217 | 11 |
| [app/ui/list_view.py](../../app/ui/list_view.py) | 382 | 29 |
| [app/ui/list_view_image_loader.py](../../app/ui/list_view_image_loader.py) | 361 | 22 |
| [app/ui/main_window/__init__.py](../../app/ui/main_window/__init__.py) | 3 | 0 |
| [app/ui/main_window/builders/__init__.py](../../app/ui/main_window/builders/__init__.py) | 9 | 0 |
| [app/ui/main_window/builders/nav.py](../../app/ui/main_window/builders/nav.py) | 304 | 11 |
| [app/ui/main_window/builders/workspace.py](../../app/ui/main_window/builders/workspace.py) | 692 | 4 |
| [app/ui/main_window/constants.py](../../app/ui/main_window/constants.py) | 50 | 0 |
| [app/ui/main_window/frame.py](../../app/ui/main_window/frame.py) | 87 | 3 |
| [app/ui/main_window/tools.py](../../app/ui/main_window/tools.py) | 176 | 16 |
| [app/ui/main_window/window.py](../../app/ui/main_window/window.py) | 445 | 16 |
| [app/ui/messages.py](../../app/ui/messages.py) | 246 | 14 |
| [app/ui/ocr_review_panel.py](../../app/ui/ocr_review_panel.py) | 102 | 7 |
| [app/ui/search_replace_panel.py](../../app/ui/search_replace_panel.py) | 367 | 10 |
| [app/ui/settings/about_page.py](../../app/ui/settings/about_page.py) | 28 | 1 |
| [app/ui/settings/credentials_page.py](../../app/ui/settings/credentials_page.py) | 260 | 10 |
| [app/ui/settings/export_page.py](../../app/ui/settings/export_page.py) | 28 | 1 |
| [app/ui/settings/llms_page.py](../../app/ui/settings/llms_page.py) | 413 | 19 |
| [app/ui/settings/personalization_page.py](../../app/ui/settings/personalization_page.py) | 19 | 1 |
| [app/ui/settings/project_page.py](../../app/ui/settings/project_page.py) | 85 | 3 |
| [app/ui/settings/settings_dialog.py](../../app/ui/settings/settings_dialog.py) | 65 | 2 |
| [app/ui/settings/settings_page.py](../../app/ui/settings/settings_page.py) | 668 | 38 |
| [app/ui/settings/settings_ui.py](../../app/ui/settings/settings_ui.py) | 403 | 15 |
| [app/ui/settings/shortcuts_page.py](../../app/ui/settings/shortcuts_page.py) | 106 | 8 |
| [app/ui/settings/text_rendering_page.py](../../app/ui/settings/text_rendering_page.py) | 82 | 2 |
| [app/ui/settings/tools_page.py](../../app/ui/settings/tools_page.py) | 151 | 3 |
| [app/ui/settings/utils.py](../../app/ui/settings/utils.py) | 34 | 3 |
| [app/ui/splash_screen.py](../../app/ui/splash_screen.py) | 48 | 6 |
| [app/ui/startup_home.py](../../app/ui/startup_home.py) | 753 | 34 |
| [app/ui/text_layers_panel.py](../../app/ui/text_layers_panel.py) | 101 | 6 |
| [app/ui/title_bar.py](../../app/ui/title_bar.py) | 1143 | 61 |
| [app/ui/translation_context_panel.py](../../app/ui/translation_context_panel.py) | 140 | 7 |
| [app/ui/translation_rule_dialog.py](../../app/ui/translation_rule_dialog.py) | 49 | 2 |
| [app/ui/unsaved_changes_dialog.py](../../app/ui/unsaved_changes_dialog.py) | 62 | 1 |
| [app/version.py](../../app/version.py) | 1 | 0 |
| [audit/create_ui_fixtures.py](../../audit/create_ui_fixtures.py) | 19 | 0 |
| [audit/inspect_midnight_memory.py](../../audit/inspect_midnight_memory.py) | 69 | 2 |
| [audit/launch_ui_audit.py](../../audit/launch_ui_audit.py) | 21 | 0 |
| [audit/replay_midnight_memory.py](../../audit/replay_midnight_memory.py) | 108 | 3 |
| [audit/reproduce_bugs.py](../../audit/reproduce_bugs.py) | 12 | 0 |
| [audit/review_midnight_previous_draft.py](../../audit/review_midnight_previous_draft.py) | 124 | 4 |
| [audit/run_midnight_translation.py](../../audit/run_midnight_translation.py) | 345 | 13 |
| [controller.py](../../controller.py) | 1247 | 76 |
| [imkit/__init__.py](../../imkit/__init__.py) | 130 | 0 |
| [imkit/analysis.py](../../imkit/analysis.py) | 379 | 9 |
| [imkit/io.py](../../imkit/io.py) | 67 | 4 |
| [imkit/morphology.py](../../imkit/morphology.py) | 119 | 5 |
| [imkit/transforms.py](../../imkit/transforms.py) | 647 | 18 |
| [imkit/utils.py](../../imkit/utils.py) | 12 | 1 |
| [modules/__init__.py](../../modules/__init__.py) | 1 | 0 |
| [modules/detection/__init__.py](../../modules/detection/__init__.py) | 0 | 0 |
| [modules/detection/backend.py](../../modules/detection/backend.py) | 11 | 1 |
| [modules/detection/base.py](../../modules/detection/base.py) | 141 | 4 |
| [modules/detection/factory.py](../../modules/detection/factory.py) | 73 | 3 |
| [modules/detection/font/engine.py](../../modules/detection/font/engine.py) | 128 | 2 |
| [modules/detection/heuristic_lines/__init__.py](../../modules/detection/heuristic_lines/__init__.py) | 2 | 0 |
| [modules/detection/heuristic_lines/clustering.py](../../modules/detection/heuristic_lines/clustering.py) | 829 | 22 |
| [modules/detection/heuristic_lines/column_routing.py](../../modules/detection/heuristic_lines/column_routing.py) | 175 | 6 |
| [modules/detection/heuristic_lines/core.py](../../modules/detection/heuristic_lines/core.py) | 205 | 3 |
| [modules/detection/heuristic_lines/direction.py](../../modules/detection/heuristic_lines/direction.py) | 64 | 5 |
| [modules/detection/heuristic_lines/geometry.py](../../modules/detection/heuristic_lines/geometry.py) | 109 | 10 |
| [modules/detection/heuristic_lines/horizontal.py](../../modules/detection/heuristic_lines/horizontal.py) | 186 | 6 |
| [modules/detection/heuristic_lines/mask.py](../../modules/detection/heuristic_lines/mask.py) | 662 | 23 |
| [modules/detection/heuristic_lines/scoring.py](../../modules/detection/heuristic_lines/scoring.py) | 525 | 13 |
| [modules/detection/heuristic_lines/skew.py](../../modules/detection/heuristic_lines/skew.py) | 393 | 10 |
| [modules/detection/heuristic_lines/vertical.py](../../modules/detection/heuristic_lines/vertical.py) | 561 | 13 |
| [modules/detection/ppocr_lines.py](../../modules/detection/ppocr_lines.py) | 255 | 16 |
| [modules/detection/processor.py](../../modules/detection/processor.py) | 21 | 2 |
| [modules/detection/rtdetr_v2.py](../../modules/detection/rtdetr_v2.py) | 123 | 4 |
| [modules/detection/rtdetr_v2_onnx.py](../../modules/detection/rtdetr_v2_onnx.py) | 105 | 5 |
| [modules/detection/script_detection.py](../../modules/detection/script_detection.py) | 218 | 11 |
| [modules/detection/utils/__init__.py](../../modules/detection/utils/__init__.py) | 1 | 0 |
| [modules/detection/utils/bubbles.py](../../modules/detection/utils/bubbles.py) | 65 | 2 |
| [modules/detection/utils/content.py](../../modules/detection/utils/content.py) | 276 | 6 |
| [modules/detection/utils/geometry.py](../../modules/detection/utils/geometry.py) | 321 | 9 |
| [modules/detection/utils/orientation.py](../../modules/detection/utils/orientation.py) | 371 | 11 |
| [modules/detection/utils/slicer.py](../../modules/detection/utils/slicer.py) | 440 | 10 |
| [modules/detection/utils/text_lines.py](../../modules/detection/utils/text_lines.py) | 288 | 17 |
| [modules/inpainting/__init__.py](../../modules/inpainting/__init__.py) | 1 | 0 |
| [modules/inpainting/aot.py](../../modules/inpainting/aot.py) | 139 | 6 |
| [modules/inpainting/base.py](../../modules/inpainting/base.py) | 316 | 15 |
| [modules/inpainting/lama.py](../../modules/inpainting/lama.py) | 86 | 4 |
| [modules/inpainting/mi_gan.py](../../modules/inpainting/mi_gan.py) | 167 | 4 |
| [modules/inpainting/schema.py](../../modules/inpainting/schema.py) | 101 | 0 |
| [modules/ocr/base.py](../../modules/ocr/base.py) | 63 | 4 |
| [modules/ocr/factory.py](../../modules/ocr/factory.py) | 275 | 12 |
| [modules/ocr/gemini_ocr.py](../../modules/ocr/gemini_ocr.py) | 157 | 5 |
| [modules/ocr/google_ocr.py](../../modules/ocr/google_ocr.py) | 66 | 3 |
| [modules/ocr/gpt_ocr.py](../../modules/ocr/gpt_ocr.py) | 118 | 4 |
| [modules/ocr/manga_ocr/__init__.py](../../modules/ocr/manga_ocr/__init__.py) | 0 | 0 |
| [modules/ocr/manga_ocr/engine.py](../../modules/ocr/manga_ocr/engine.py) | 126 | 7 |
| [modules/ocr/manga_ocr/mobile/__init__.py](../../modules/ocr/manga_ocr/mobile/__init__.py) | 2 | 0 |
| [modules/ocr/manga_ocr/mobile/onnx_engine.py](../../modules/ocr/manga_ocr/mobile/onnx_engine.py) | 251 | 15 |
| [modules/ocr/manga_ocr/onnx_engine.py](../../modules/ocr/manga_ocr/onnx_engine.py) | 222 | 14 |
| [modules/ocr/microsoft_ocr.py](../../modules/ocr/microsoft_ocr.py) | 63 | 3 |
| [modules/ocr/ollama_review.py](../../modules/ocr/ollama_review.py) | 144 | 2 |
| [modules/ocr/oneocr_engine.py](../../modules/ocr/oneocr_engine.py) | 67 | 3 |
| [modules/ocr/oneocr_runtime.py](../../modules/ocr/oneocr_runtime.py) | 114 | 6 |
| [modules/ocr/oneocr_worker.py](../../modules/ocr/oneocr_worker.py) | 67 | 3 |
| [modules/ocr/pororo/engine.py](../../modules/ocr/pororo/engine.py) | 124 | 6 |
| [modules/ocr/pororo/main.py](../../modules/ocr/pororo/main.py) | 115 | 6 |
| [modules/ocr/pororo/onnx_engine.py](../../modules/ocr/pororo/onnx_engine.py) | 336 | 12 |
| [modules/ocr/pororo/pororo/__init__.py](../../modules/ocr/pororo/pororo/__init__.py) | 2 | 0 |
| [modules/ocr/pororo/pororo/__version__.py](../../modules/ocr/pororo/pororo/__version__.py) | 1 | 0 |
| [modules/ocr/pororo/pororo/models/brainOCR/__init__.py](../../modules/ocr/pororo/pororo/models/brainOCR/__init__.py) | 1 | 0 |
| [modules/ocr/pororo/pororo/models/brainOCR/_dataset.py](../../modules/ocr/pororo/pororo/models/brainOCR/_dataset.py) | 35 | 3 |
| [modules/ocr/pororo/pororo/models/brainOCR/_modules.py](../../modules/ocr/pororo/pororo/models/brainOCR/_modules.py) | 618 | 25 |
| [modules/ocr/pororo/pororo/models/brainOCR/brainocr.py](../../modules/ocr/pororo/pororo/models/brainOCR/brainocr.py) | 248 | 6 |
| [modules/ocr/pororo/pororo/models/brainOCR/craft.py](../../modules/ocr/pororo/pororo/models/brainOCR/craft.py) | 103 | 4 |
| [modules/ocr/pororo/pororo/models/brainOCR/craft_utils.py](../../modules/ocr/pororo/pororo/models/brainOCR/craft_utils.py) | 309 | 5 |
| [modules/ocr/pororo/pororo/models/brainOCR/detection.py](../../modules/ocr/pororo/pororo/models/brainOCR/detection.py) | 112 | 4 |
| [modules/ocr/pororo/pororo/models/brainOCR/imgproc.py](../../modules/ocr/pororo/pororo/models/brainOCR/imgproc.py) | 89 | 4 |
| [modules/ocr/pororo/pororo/models/brainOCR/model.py](../../modules/ocr/pororo/pororo/models/brainOCR/model.py) | 120 | 2 |
| [modules/ocr/pororo/pororo/models/brainOCR/modules/__init__.py](../../modules/ocr/pororo/pororo/models/brainOCR/modules/__init__.py) | 0 | 0 |
| [modules/ocr/pororo/pororo/models/brainOCR/modules/basenet.py](../../modules/ocr/pororo/pororo/models/brainOCR/modules/basenet.py) | 79 | 3 |
| [modules/ocr/pororo/pororo/models/brainOCR/modules/feature_extraction.py](../../modules/ocr/pororo/pororo/models/brainOCR/modules/feature_extraction.py) | 328 | 10 |
| [modules/ocr/pororo/pororo/models/brainOCR/modules/prediction.py](../../modules/ocr/pororo/pororo/models/brainOCR/modules/prediction.py) | 99 | 5 |
| [modules/ocr/pororo/pororo/models/brainOCR/modules/sequence_modeling.py](../../modules/ocr/pororo/pororo/models/brainOCR/modules/sequence_modeling.py) | 24 | 2 |
| [modules/ocr/pororo/pororo/models/brainOCR/modules/transformation.py](../../modules/ocr/pororo/pororo/models/brainOCR/modules/transformation.py) | 198 | 10 |
| [modules/ocr/pororo/pororo/models/brainOCR/recognition.py](../../modules/ocr/pororo/pororo/models/brainOCR/recognition.py) | 331 | 16 |
| [modules/ocr/pororo/pororo/models/brainOCR/utils.py](../../modules/ocr/pororo/pororo/models/brainOCR/utils.py) | 736 | 23 |
| [modules/ocr/pororo/pororo/pororo.py](../../modules/ocr/pororo/pororo/pororo.py) | 123 | 3 |
| [modules/ocr/pororo/pororo/tasks/__init__.py](../../modules/ocr/pororo/pororo/tasks/__init__.py) | 19 | 0 |
| [modules/ocr/pororo/pororo/tasks/optical_character_recognition.py](../../modules/ocr/pororo/pororo/tasks/optical_character_recognition.py) | 184 | 7 |
| [modules/ocr/pororo/pororo/tasks/utils/__init__.py](../../modules/ocr/pororo/pororo/tasks/utils/__init__.py) | 0 | 0 |
| [modules/ocr/pororo/pororo/tasks/utils/base.py](../../modules/ocr/pororo/pororo/tasks/utils/base.py) | 176 | 16 |
| [modules/ocr/pororo/pororo/tasks/utils/config.py](../../modules/ocr/pororo/pororo/tasks/utils/config.py) | 126 | 0 |
| [modules/ocr/pororo/pororo/tasks/utils/download_utils.py](../../modules/ocr/pororo/pororo/tasks/utils/download_utils.py) | 328 | 8 |
| [modules/ocr/pororo/pororo/tasks/utils/tokenizer.py](../../modules/ocr/pororo/pororo/tasks/utils/tokenizer.py) | 100 | 3 |
| [modules/ocr/pororo/pororo/utils.py](../../modules/ocr/pororo/pororo/utils.py) | 76 | 2 |
| [modules/ocr/pororo/utils/__init__.py](../../modules/ocr/pororo/utils/__init__.py) | 0 | 0 |
| [modules/ocr/pororo/utils/image_util.py](../../modules/ocr/pororo/utils/image_util.py) | 64 | 0 |
| [modules/ocr/ppocr/__init__.py](../../modules/ocr/ppocr/__init__.py) | 2 | 0 |
| [modules/ocr/ppocr/engine.py](../../modules/ocr/ppocr/engine.py) | 352 | 14 |
| [modules/ocr/ppocr/postprocessing.py](../../modules/ocr/ppocr/postprocessing.py) | 216 | 11 |
| [modules/ocr/ppocr/preprocessing.py](../../modules/ocr/ppocr/preprocessing.py) | 114 | 5 |
| [modules/ocr/ppocr/typings.py](../../modules/ocr/ppocr/typings.py) | 33 | 0 |
| [modules/ocr/processor.py](../../modules/ocr/processor.py) | 136 | 11 |
| [modules/rendering/__init__.py](../../modules/rendering/__init__.py) | 1 | 0 |
| [modules/rendering/emotion_fonts.py](../../modules/rendering/emotion_fonts.py) | 134 | 10 |
| [modules/rendering/hyphen_textwrap.py](../../modules/rendering/hyphen_textwrap.py) | 509 | 14 |
| [modules/rendering/render.py](../../modules/rendering/render.py) | 516 | 17 |
| [modules/translation/base.py](../../modules/translation/base.py) | 214 | 9 |
| [modules/translation/config.py](../../modules/translation/config.py) | 181 | 4 |
| [modules/translation/correction_rules.py](../../modules/translation/correction_rules.py) | 44 | 3 |
| [modules/translation/deepl.py](../../modules/translation/deepl.py) | 67 | 5 |
| [modules/translation/emotion_response.py](../../modules/translation/emotion_response.py) | 60 | 3 |
| [modules/translation/factory.py](../../modules/translation/factory.py) | 157 | 4 |
| [modules/translation/llm/base.py](../../modules/translation/llm/base.py) | 171 | 8 |
| [modules/translation/llm/claude.py](../../modules/translation/llm/claude.py) | 94 | 3 |
| [modules/translation/llm/custom.py](../../modules/translation/llm/custom.py) | 31 | 2 |
| [modules/translation/llm/deepseek.py](../../modules/translation/llm/deepseek.py) | 31 | 2 |
| [modules/translation/llm/gemini.py](../../modules/translation/llm/gemini.py) | 296 | 7 |
| [modules/translation/llm/gpt.py](../../modules/translation/llm/gpt.py) | 116 | 4 |
| [modules/translation/llm/ollama.py](../../modules/translation/llm/ollama.py) | 357 | 9 |
| [modules/translation/llm/ollama_provider.py](../../modules/translation/llm/ollama_provider.py) | 198 | 10 |
| [modules/translation/microsoft.py](../../modules/translation/microsoft.py) | 117 | 4 |
| [modules/translation/processor.py](../../modules/translation/processor.py) | 127 | 4 |
| [modules/translation/project_context.py](../../modules/translation/project_context.py) | 119 | 4 |
| [modules/translation/service.py](../../modules/translation/service.py) | 291 | 5 |
| [modules/translation/story_context.py](../../modules/translation/story_context.py) | 147 | 5 |
| [modules/translation/story_facts.py](../../modules/translation/story_facts.py) | 240 | 13 |
| [modules/translation/story_memory.py](../../modules/translation/story_memory.py) | 126 | 6 |
| [modules/translation/yandex.py](../../modules/translation/yandex.py) | 89 | 4 |
| [modules/utils/__init__.py](../../modules/utils/__init__.py) | 3 | 0 |
| [modules/utils/archives.py](../../modules/utils/archives.py) | 510 | 19 |
| [modules/utils/common_utils.py](../../modules/utils/common_utils.py) | 44 | 3 |
| [modules/utils/device.py](../../modules/utils/device.py) | 304 | 11 |
| [modules/utils/download.py](../../modules/utils/download.py) | 658 | 17 |
| [modules/utils/download_file.py](../../modules/utils/download_file.py) | 244 | 5 |
| [modules/utils/file_handler.py](../../modules/utils/file_handler.py) | 183 | 9 |
| [modules/utils/gpu_runtime.py](../../modules/utils/gpu_runtime.py) | 137 | 5 |
| [modules/utils/image_utils.py](../../modules/utils/image_utils.py) | 551 | 12 |
| [modules/utils/inpainting.py](../../modules/utils/inpainting.py) | 303 | 15 |
| [modules/utils/language_utils.py](../../modules/utils/language_utils.py) | 209 | 15 |
| [modules/utils/memlog.py](../../modules/utils/memlog.py) | 326 | 11 |
| [modules/utils/onnx.py](../../modules/utils/onnx.py) | 61 | 2 |
| [modules/utils/paths.py](../../modules/utils/paths.py) | 36 | 2 |
| [modules/utils/pipeline_config.py](../../modules/utils/pipeline_config.py) | 112 | 6 |
| [modules/utils/platform_utils.py](../../modules/utils/platform_utils.py) | 17 | 1 |
| [modules/utils/runtime.py](../../modules/utils/runtime.py) | 34 | 1 |
| [modules/utils/textblock.py](../../modules/utils/textblock.py) | 320 | 12 |
| [modules/utils/torch_autocast.py](../../modules/utils/torch_autocast.py) | 76 | 5 |
| [modules/utils/translator_utils.py](../../modules/utils/translator_utils.py) | 93 | 8 |
| [moxzk.py](../../moxzk.py) | 409 | 21 |
| [pipeline/__init__.py](../../pipeline/__init__.py) | 1 | 0 |
| [pipeline/batch_processor.py](../../pipeline/batch_processor.py) | 594 | 7 |
| [pipeline/block_detection.py](../../pipeline/block_detection.py) | 156 | 9 |
| [pipeline/cache_manager.py](../../pipeline/cache_manager.py) | 383 | 21 |
| [pipeline/engine.py](../../pipeline/engine.py) | 281 | 10 |
| [pipeline/inpainting.py](../../pipeline/inpainting.py) | 1034 | 28 |
| [pipeline/inpainting_boxes.py](../../pipeline/inpainting_boxes.py) | 50 | 1 |
| [pipeline/main_pipeline.py](../../pipeline/main_pipeline.py) | 165 | 17 |
| [pipeline/ocr_handler.py](../../pipeline/ocr_handler.py) | 129 | 3 |
| [pipeline/segmentation_handler.py](../../pipeline/segmentation_handler.py) | 44 | 2 |
| [pipeline/translation_handler.py](../../pipeline/translation_handler.py) | 216 | 5 |
| [pipeline/virtual_page.py](../../pipeline/virtual_page.py) | 58 | 6 |
| [pipeline/webtoon_batch/__init__.py](../../pipeline/webtoon_batch/__init__.py) | 3 | 0 |
| [pipeline/webtoon_batch/chunk.py](../../pipeline/webtoon_batch/chunk.py) | 501 | 18 |
| [pipeline/webtoon_batch/flow.py](../../pipeline/webtoon_batch/flow.py) | 773 | 14 |
| [pipeline/webtoon_batch/processor.py](../../pipeline/webtoon_batch/processor.py) | 77 | 3 |
| [pipeline/webtoon_batch/render.py](../../pipeline/webtoon_batch/render.py) | 283 | 3 |
| [pipeline/webtoon_utils.py](../../pipeline/webtoon_utils.py) | 331 | 11 |
| [tests/test_audit_regressions.py](../../tests/test_audit_regressions.py) | 358 | 23 |
| [tests/test_brush_cursor_size.py](../../tests/test_brush_cursor_size.py) | 112 | 5 |
| [tests/test_color_picker.py](../../tests/test_color_picker.py) | 220 | 10 |
| [tests/test_dayu_theme_rendering.py](../../tests/test_dayu_theme_rendering.py) | 160 | 8 |
| [tests/test_device.py](../../tests/test_device.py) | 105 | 9 |
| [tests/test_drawing_and_rasterizer.py](../../tests/test_drawing_and_rasterizer.py) | 133 | 5 |
| [tests/test_emotion_fonts.py](../../tests/test_emotion_fonts.py) | 99 | 9 |
| [tests/test_export_progress.py](../../tests/test_export_progress.py) | 88 | 6 |
| [tests/test_font_settings_integration.py](../../tests/test_font_settings_integration.py) | 143 | 10 |
| [tests/test_gemini_translation.py](../../tests/test_gemini_translation.py) | 383 | 27 |
| [tests/test_gpu_runtime.py](../../tests/test_gpu_runtime.py) | 80 | 12 |
| [tests/test_heuristic_lines.py](../../tests/test_heuristic_lines.py) | 31 | 3 |
| [tests/test_hold_space_pan.py](../../tests/test_hold_space_pan.py) | 154 | 7 |
| [tests/test_image_navigation_cache.py](../../tests/test_image_navigation_cache.py) | 79 | 3 |
| [tests/test_inpainting_device.py](../../tests/test_inpainting_device.py) | 41 | 4 |
| [tests/test_layout_warning.py](../../tests/test_layout_warning.py) | 64 | 3 |
| [tests/test_list_view_image_loader_cache.py](../../tests/test_list_view_image_loader_cache.py) | 58 | 1 |
| [tests/test_live_font_size.py](../../tests/test_live_font_size.py) | 60 | 1 |
| [tests/test_local_first_mode.py](../../tests/test_local_first_mode.py) | 146 | 11 |
| [tests/test_messages.py](../../tests/test_messages.py) | 24 | 1 |
| [tests/test_ollama_ocr_review.py](../../tests/test_ollama_ocr_review.py) | 130 | 9 |
| [tests/test_ollama_provider.py](../../tests/test_ollama_provider.py) | 103 | 12 |
| [tests/test_ollama_toolbar.py](../../tests/test_ollama_toolbar.py) | 112 | 7 |
| [tests/test_ollama_translation.py](../../tests/test_ollama_translation.py) | 175 | 18 |
| [tests/test_oneocr_runtime.py](../../tests/test_oneocr_runtime.py) | 58 | 4 |
| [tests/test_onnx_fallback.py](../../tests/test_onnx_fallback.py) | 27 | 2 |
| [tests/test_outline_width_control.py](../../tests/test_outline_width_control.py) | 38 | 2 |
| [tests/test_page_list_diagnose.py](../../tests/test_page_list_diagnose.py) | 335 | 20 |
| [tests/test_pipeline_engine.py](../../tests/test_pipeline_engine.py) | 178 | 10 |
| [tests/test_project_context.py](../../tests/test_project_context.py) | 143 | 10 |
| [tests/test_project_session.py](../../tests/test_project_session.py) | 145 | 6 |
| [tests/test_repair_brush.py](../../tests/test_repair_brush.py) | 131 | 13 |
| [tests/test_restored_page_drag.py](../../tests/test_restored_page_drag.py) | 51 | 1 |
| [tests/test_retranslation.py](../../tests/test_retranslation.py) | 281 | 13 |
| [tests/test_retranslation_flow.py](../../tests/test_retranslation_flow.py) | 349 | 11 |
| [tests/test_search_highlights.py](../../tests/test_search_highlights.py) | 206 | 15 |
| [tests/test_search_replace_navigation.py](../../tests/test_search_replace_navigation.py) | 170 | 9 |
| [tests/test_search_replace_sync.py](../../tests/test_search_replace_sync.py) | 58 | 1 |
| [tests/test_story_context.py](../../tests/test_story_context.py) | 65 | 3 |
| [tests/test_story_facts.py](../../tests/test_story_facts.py) | 143 | 13 |
| [tests/test_story_memory_rebuild.py](../../tests/test_story_memory_rebuild.py) | 145 | 11 |
| [tests/test_text_block_item_matching.py](../../tests/test_text_block_item_matching.py) | 55 | 3 |
| [tests/test_text_rotation_control.py](../../tests/test_text_rotation_control.py) | 86 | 1 |
| [tests/test_thai_qt_translation.py](../../tests/test_thai_qt_translation.py) | 80 | 6 |
| [tests/test_thai_rendering.py](../../tests/test_thai_rendering.py) | 33 | 2 |
| [tests/test_translation_context_panel.py](../../tests/test_translation_context_panel.py) | 64 | 4 |
| [tests/test_translation_factory_ollama.py](../../tests/test_translation_factory_ollama.py) | 35 | 5 |
| [tests/test_translation_rules.py](../../tests/test_translation_rules.py) | 317 | 23 |
| [tests/test_translation_service.py](../../tests/test_translation_service.py) | 211 | 12 |
| [tests/test_undo_regressions.py](../../tests/test_undo_regressions.py) | 253 | 12 |
| [tests/test_unsaved_changes_dialog.py](../../tests/test_unsaved_changes_dialog.py) | 28 | 1 |
| [tests/test_windows_frame.py](../../tests/test_windows_frame.py) | 38 | 2 |
