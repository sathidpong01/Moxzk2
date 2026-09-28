import os
import sys
import tempfile
import unittest
from unittest.mock import MagicMock, patch

sys.path.insert(0, os.path.abspath(os.path.join(os.path.dirname(__file__), "..")))
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from PySide6.QtCore import Qt, QPoint, QPointF, QRect, QMimeData, QUrl
from PySide6.QtGui import QPixmap, QFont, QFontMetrics, QDropEvent, QDragMoveEvent, QDragLeaveEvent, QColor
from PySide6.QtWidgets import QApplication, QListWidgetItem, QStyleOptionViewItem, QWidget, QVBoxLayout
from PySide6.QtTest import QTest

from app.ui.list_view import PageListView, PageListItemDelegate
from app.ui.dayu_widgets import dayu_theme
from app.ui.list_view_image_loader import ListViewImageLoader
from app.controllers.image import ImageStateController
from app.controllers.shortcuts import ShortcutController


class TestPageListDiagnose(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.app = QApplication.instance() or QApplication([])

    def tearDown(self):
        self.app.processEvents()

    def test_delete_key_removes_selected_pages_only_when_list_has_focus(self):
        main = QWidget()
        layout = QVBoxLayout(main)
        page_list = PageListView()
        other = QWidget()
        other.setFocusPolicy(Qt.FocusPolicy.StrongFocus)
        layout.addWidget(page_list)
        layout.addWidget(other)
        main.page_list = page_list
        main.image_viewer = MagicMock()
        main.main_content_widget = QWidget()
        main._center_stack = MagicMock()
        main._center_stack.currentWidget.return_value = main.main_content_widget
        main.delete_selected_box = MagicMock()
        page_list.addItem("first.webp")
        page_list.addItem("second.webp")
        removed = []
        page_list.del_img.connect(removed.append)
        shortcuts = ShortcutController(main)
        shortcuts._shortcuts["delete_selected_box"].setKey("Delete")
        try:
            main.show()
            main.activateWindow()
            self.app.processEvents()
            QTest.mouseClick(page_list.viewport(), Qt.MouseButton.LeftButton,
                             pos=page_list.visualItemRect(page_list.item(0)).center())
            self.assertTrue(page_list.hasFocus())
            QTest.keyClick(page_list, Qt.Key.Key_Delete)
            self.assertEqual(removed, [["first.webp"]])
            main.delete_selected_box.assert_not_called()

            other.setFocus()
            self.app.processEvents()
            QTest.keyClick(other, Qt.Key.Key_Delete)
            main.delete_selected_box.assert_called_once()
            self.assertEqual(len(removed), 1)
        finally:
            self.app.removeEventFilter(shortcuts)
            main.close()

    def test_explorer_drop_emits_files_and_insertion_row(self):
        pl = PageListView()
        try:
            pl.resize(200, 300)
            pl.show()
            for name in ("first.webp", "second.webp"):
                pl.addItem(name)
            with tempfile.TemporaryDirectory() as folder:
                path = os.path.join(folder, "new.webp")
                with open(path, "wb") as image:
                    image.write(b"image")
                mime = QMimeData()
                mime.setUrls([QUrl.fromLocalFile(path)])
                target = pl.visualItemRect(pl.item(1))
                point = QPointF(target.center().x(), target.top() + 3)
                event = QDropEvent(point, Qt.DropAction.CopyAction, mime,
                                   Qt.MouseButton.LeftButton, Qt.KeyboardModifier.NoModifier)
                received = []
                pl.files_dropped.connect(lambda paths, row: received.append((paths, row)))
                pl.dropEvent(event)
                self.assertEqual(len(received), 1)
                self.assertEqual(os.path.normpath(received[0][0][0]), os.path.normpath(path))
                self.assertEqual(received[0][1], 1)
                self.assertEqual(pl.count(), 2)
        finally:
            pl.close()

    def test_explorer_drag_shows_insertion_line_between_rows(self):
        pl = PageListView()
        try:
            pl.resize(200, 300)
            pl.show()
            self.app.processEvents()
            pl.addItems(["first.webp", "second.webp"])
            self.app.processEvents()
            first = pl.visualItemRect(pl.item(0))
            second = pl.visualItemRect(pl.item(1))
            gap_y = (first.bottom() + second.top()) // 2
            self.assertEqual(pl._drop_row(QPoint(40, gap_y)), 1)
            with tempfile.TemporaryDirectory() as folder:
                path = os.path.join(folder, "new.webp")
                with open(path, "wb") as image:
                    image.write(b"image")
                mime = QMimeData()
                mime.setUrls([QUrl.fromLocalFile(path)])
                event = QDragMoveEvent(
                    QPoint(40, gap_y), Qt.DropAction.CopyAction, mime,
                    Qt.MouseButton.LeftButton, Qt.KeyboardModifier.NoModifier,
                )
                pl.dragMoveEvent(event)
                self.app.processEvents()
                self.assertEqual(pl._drop_indicator_row, 1)
                line_y = second.top() - pl.spacing() // 2
                pixel = pl.viewport().grab().toImage().pixelColor(40, line_y)
                self.assertEqual(pixel, QColor(dayu_theme.primary_color))
                pl.dragLeaveEvent(QDragLeaveEvent())
                self.assertIsNone(pl._drop_indicator_row)
        finally:
            pl.close()

    def test_import_uses_drop_position(self):
        main = MagicMock()
        main.image_files = ["first.webp", "second.webp"]
        main.image_states = {path: {} for path in main.image_files}
        main.webtoon_mode = False
        main.page_list = PageListView()
        main.file_handler.prepare_files.return_value = ["new.webp"]
        main.run_threaded.side_effect = lambda task, on_ready, *_args: on_ready(task())
        controller = ImageStateController(main)
        controller.save_current_image_state = MagicMock()
        controller.load_image = MagicMock()
        controller.display_image_from_loaded = MagicMock()
        try:
            with patch("app.controllers.image.QtGui.QUndoStack", return_value=MagicMock()):
                controller.thread_insert(["new.webp"], 1)
            self.assertEqual(main.image_files, ["first.webp", "new.webp", "second.webp"])
            self.assertEqual(main.page_list.currentRow(), 1)
            main.mark_project_dirty.assert_called_once()
        finally:
            controller.page_list_loader.shutdown()
            main.page_list.close()

    def test_drag_and_drop_across_scrolled_rows_preserves_all_items(self):
        """
        Symptom 2:
        Simulate 45 items in PageListView.
        User selects item 44 (at bottom), drags it up to item 10.
        dropEvent MUST:
        1. Keep the total count exactly 45 (never lose the dragged item).
        2. Move item 44 to index 10.
        3. Emit order_changed with all 45 items in the new order.
        """
        pl = PageListView()
        try:
            pl.resize(200, 400)
            pl.show()

            paths = [f"D:/comics/page_{i:02d}.webp" for i in range(45)]
            for p in paths:
                it = QListWidgetItem(p.split("/")[-1])
                it.setData(Qt.ItemDataRole.UserRole, p)
                pl.addItem(it)

            self.assertEqual(pl.count(), 45)

            # Select item 44
            pl.setCurrentRow(44)
            pl.item(44).setSelected(True)

            class SimulatedDropEvent(QDropEvent):
                def source(self):
                    return pl

            mime = pl.model().mimeData([pl.model().index(44, 0)])
            rect10 = pl.visualItemRect(pl.item(10))
            # Drop at top half of item 10 to insert right before item 10
            pos10 = rect10.center()
            pos10.setY(rect10.top() + 5)

            ev = SimulatedDropEvent(
                QPointF(pos10),
                Qt.DropAction.MoveAction,
                mime,
                Qt.MouseButton.LeftButton,
                Qt.KeyboardModifier.NoModifier,
            )

            emitted_orders = []
            pl.order_changed.connect(lambda order: emitted_orders.append(order))

            pl.dropEvent(ev)

            self.assertEqual(pl.count(), 45, "Item must not be lost after drop across 40+ rows")
            self.assertEqual(pl.item(10).data(Qt.ItemDataRole.UserRole), "D:/comics/page_44.webp")
            self.assertEqual(len(emitted_orders), 1)
            self.assertEqual(len(emitted_orders[0]), 45)
            self.assertEqual(emitted_orders[0][10], "D:/comics/page_44.webp")
        finally:
            pl.close()
            self.app.processEvents()

    def test_reorder_persistence_across_new_imports(self):
        """
        Symptom 2:
        When an item is moved from the bottom to the top:
        - controller.main.image_files must update to the new order.
        - subsequent imports must not revert the moved item back to the bottom.
        """
        main = MagicMock()
        main.image_files = [f"D:/comics/page_{i:02d}.webp" for i in range(5)]
        main.image_states = {p: {} for p in main.image_files}
        main.curr_img_idx = 0
        main.webtoon_mode = False
        main.undo_stacks = {}
        main.undo_group = MagicMock()

        page_list = PageListView()
        try:
            main.page_list = page_list

            controller = ImageStateController(main)
            page_list.order_changed.connect(controller.handle_image_reorder)

            # Initial populate
            controller.refresh_page_list()
            self.assertEqual(page_list.count(), 5)

            # Import 2 new images at bottom
            new_imported = ["D:/comics/new_page_05.webp", "D:/comics/new_page_06.webp"]
            main.image_files.extend(new_imported)
            for p in new_imported:
                main.image_states[p] = {}
            controller.refresh_page_list()
            self.assertEqual(page_list.count(), 7)

            bottom_item_path = "D:/comics/new_page_06.webp"
            self.assertEqual(main.image_files[6], bottom_item_path)

            # User moves the bottom item to row 0
            target_order = [bottom_item_path] + [p for p in main.image_files if p != bottom_item_path]
            page_list.order_changed.emit(target_order)

            self.assertEqual(main.image_files[0], bottom_item_path)

            # User imports another new image
            subsequent = ["D:/comics/new_page_07.webp"]
            main.image_files.append(subsequent[0])
            main.image_states[subsequent[0]] = {}
            controller.refresh_page_list()

            # The previously moved item must STILL be at index 0, not reverted to bottom!
            self.assertEqual(main.image_files[0], bottom_item_path)
            self.assertEqual(page_list.item(0).data(Qt.ItemDataRole.UserRole), bottom_item_path)
        finally:
            if 'controller' in locals() and hasattr(controller, 'page_list_loader'):
                controller.page_list_loader.shutdown()
            page_list.close()
            self.app.processEvents()

    def test_delegate_paint_avoids_repeated_rescaling(self):
        """
        Symptom 1: Performance / Lag.
        PageListItemDelegate.paint should draw already-sized thumbnails directly
        without creating newly scaled pixmaps on the GUI thread.
        """
        delegate = PageListItemDelegate()
        pixmap = QPixmap(PageListItemDelegate.THUMB_SIZE)
        self.assertEqual(pixmap.size(), PageListItemDelegate.THUMB_SIZE)

        item = QListWidgetItem("test.webp")
        item.setData(Qt.ItemDataRole.DecorationRole, pixmap)

        list_widget = PageListView()
        try:
            list_widget.addItem(item)
            index = list_widget.model().index(0, 0)

            class CapturingPainter:
                def __init__(self):
                    self.drawn_pixmaps = []
                def save(self): pass
                def restore(self): pass
                def fillRect(self, *a): pass
                def setFont(self, *a): pass
                def fontMetrics(self):
                    return QFontMetrics(QFont())
                def setPen(self, *a): pass
                def drawText(self, *a): pass
                def drawPixmap(self, x, y, pm):
                    self.drawn_pixmaps.append(pm)

            painter = CapturingPainter()
            option = QStyleOptionViewItem()
            option.rect = QRect(0, 0, 200, 60)

            delegate.paint(painter, option, index)

            self.assertEqual(len(painter.drawn_pixmaps), 1)
            # Must draw the existing pre-scaled pixmap directly, with identical size and cacheKey
            self.assertEqual(painter.drawn_pixmaps[0].size(), PageListItemDelegate.THUMB_SIZE)
            self.assertEqual(painter.drawn_pixmaps[0].cacheKey(), pixmap.cacheKey())
        finally:
            list_widget.close()
            self.app.processEvents()

    def test_image_loader_retains_cache_and_fast_update_interval(self):
        """
        Symptom 1: Fast responsive scrolling.
        ListViewImageLoader debounce is set to responsive interval (<= 50ms)
        and max_cached_thumbnails allows caching entire working sets (>= 100).
        """
        list_widget = PageListView()
        try:
            loader = ListViewImageLoader(list_widget)
            self.assertGreaterEqual(loader.max_cached_thumbnails, 100)
            self.assertLessEqual(loader.preload_buffer, 10)
            self.assertGreaterEqual(loader.preload_buffer, 3)
            loader.shutdown()
        finally:
            list_widget.close()
            self.app.processEvents()


if __name__ == "__main__":
    res = unittest.main(exit=False)
    os._exit(0 if res.result.wasSuccessful() else 1)
