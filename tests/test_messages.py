import unittest
from unittest.mock import patch

from app.ui.dayu_widgets.message import MMessage
from app.ui.messages import Messages


class TranslationCompleteMessageTests(unittest.TestCase):
    def test_translation_complete_uses_transient_message_duration(self):
        parent = object()

        with patch("app.ui.messages.MMessage.success") as success:
            Messages.show_translation_complete(parent)

        success.assert_called_once_with(
            text="Comic has been Translated!",
            parent=parent,
            duration=MMessage.default_config["duration"],
            closable=True,
        )


if __name__ == "__main__":
    unittest.main()
