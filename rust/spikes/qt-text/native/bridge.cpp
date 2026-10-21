// Narrow experimental C ABI: no Qt object, allocation or exception crosses into Rust.
#include <QtCore/QJsonArray>
#include <QtCore/QJsonDocument>
#include <QtCore/QJsonObject>
#include <QtGui/QAbstractTextDocumentLayout>
#include <QtGui/QFontDatabase>
#include <QtGui/QFontMetricsF>
#include <QtGui/QGuiApplication>
#include <QtGui/QPainter>
#include <QtGui/QPainterPath>
#include <QtGui/QTextBlock>
#include <QtGui/QTextCursor>
#include <QtGui/QTextDocument>
#include <QtGui/QTextLayout>
#include <QtWidgets/QApplication>
#include <QtWidgets/QGraphicsScene>
#include <QtWidgets/QGraphicsTextItem>
#include <QtWidgets/QGraphicsPixmapItem>
#include <QtWidgets/QGraphicsPathItem>
#include <QtCore/QRegularExpression>
#include <QtCore/QBuffer>
#include <QtCore/QThread>
#include <QtGui/QImageWriter>
#include <QtGui/QImageReader>
#include <cmath>
#include <algorithm>
#include <cstring>
#include <exception>
#include <memory>
#include <stdexcept>

static std::unique_ptr<QGuiApplication> &applicationStorage() {
    static std::unique_ptr<QGuiApplication> app;
    return app;
}

static QGuiApplication &application() {
    // All calls are synchronous on the Rust main thread. Destroy before process exit.
    static int argc = 1;
    static char name[] = "moxzk-qt-text-spike";
    static char *argv[] = {name, nullptr};
    auto &app = applicationStorage();
    if (auto *existing = qobject_cast<QGuiApplication *>(QCoreApplication::instance())) {
        if (existing->thread() != QThread::currentThread())
            throw std::runtime_error("Qt operation must run on the application thread");
        return *existing;
    }
    if (!app) app = std::make_unique<QApplication>(argc, argv);
    return *app;
}


extern "C" __declspec(dllexport) void moxzk_qt_shutdown() noexcept {
    // Call on the same thread that initialized QGuiApplication, before it exits.
    applicationStorage().reset();
}

static QJsonArray rect(const QRectF &r) {
    return {r.x(), r.y(), r.width(), r.height()};
}

#include "vertical.cpp"
#include "page.cpp"
#include "image_io.cpp"
#include "format.cpp"
#include "search.cpp"
#include "translation.cpp"

// Focused port of current CharacterStyle/LineLayoutNode policies for the fixture.
// Qt supplies metrics, glyph outlines, shaping, fallback and rasterization.
static QJsonArray vertical(QTextDocument &doc, QPainter &painter, const QFont &font) {
    const QFontMetricsF fm(font);
    const auto wood = fm.tightBoundingRect(QString::fromUtf8("木"));
    const auto ah = fm.tightBoundingRect(QString::fromUtf8("啊"));
    const QRectF tight(std::min(wood.left(), ah.left()), wood.top(),
                       std::max(wood.right(), ah.right()) - std::min(wood.left(), ah.left()), wood.height());
    const auto standard = fm.boundingRect(QString::fromUtf8("木"));
    const double extra = tight.height() * 0.15;
    const double columnWidth = tight.width();
    auto block = doc.begin();
    block.clearLayout();
    auto *layout = block.layout();
    auto option = doc.defaultTextOption();
    option.setWrapMode(QTextOption::WrapAnywhere);
    layout->setTextOption(option);
    layout->beginLayout();
    QJsonArray geometry;
    double x = 100 - columnWidth;
    double y = 0;
    while (true) {
        auto line = layout->createLine();
        if (!line.isValid()) break;
        line.setLineWidth(columnWidth);
        line.setNumColumns(1);
        const auto text = block.text().mid(line.textStart(), line.textLength());
        const auto ch = text.front();
        const bool open = ch.category() == QChar::Punctuation_Open;
        const bool close = ch.category() == QChar::Punctuation_Close;
        const bool rotate = open || close;
        const bool centered = QString::fromUtf8("。．，、·：；！？").contains(ch);
        const auto charTight = fm.tightBoundingRect(text);
        const double base = rotate ? line.naturalTextWidth() :
            centered ? charTight.height() + fm.descent() : tight.height();
        const double advance = base + extra;
        if (y + advance - extra > 352) {
            x -= columnWidth * 1.2;
            y = 0;
        }
        line.setPosition({x, y});
        QPainterPath path;
        path.addText({0, line.ascent()}, font, text);
        const auto raw = path.boundingRect();
        const QRectF precise(std::max(0.0, raw.x()), std::max(0.0, raw.y()),
                             std::max(1.0, raw.width()), std::max(1.0, raw.height()));
        double xo = -precise.x() + (columnWidth - precise.width()) / 2;
        double yo = std::min(standard.top() - tight.top(), -tight.top() - line.ascent());
        if (rotate) {
            xo = -precise.x();
            yo = -precise.y() - precise.height();
            if (open) yo -= columnWidth - precise.height();
        } else if (centered) {
            yo = -precise.y();
            if (ch != QChar(0xff01) && ch != QChar(0xff1f))
                yo += (charTight.height() + fm.descent() - precise.height()) / 2;
        }
        geometry.append(QJsonObject{{"char", text}, {"advance", advance}, {"x", x}, {"y", y},
            {"standard_tight", rect(tight)}, {"char_tight", rect(charTight)}, {"descent", fm.descent()}});
        painter.save();
        if (rotate) painter.setTransform(QTransform(0, 1, -1, 0, x + y, y - x), true);
        line.draw(&painter, {xo, yo});
        painter.restore();
        y += advance;
    }
    layout->endLayout();
    return geometry;
}

extern "C" __declspec(dllexport) int moxzk_qt_render(
    const char *input, size_t inputLength, unsigned char *rgba, size_t rgbaLength,
    char *metadata, size_t metadataCapacity, size_t *metadataLength) noexcept {
    // Caller owns all buffers; check bounds before touching them. Failure returns UTF-8 diagnostics.
    if (!input || !rgba || !metadata || !metadataLength || inputLength > 100000 ||
        rgbaLength != 800 * 400 * 4 || metadataCapacity < 2) return 2;
    auto copyMetadata = [&](const QByteArray &bytes) {
        if (static_cast<size_t>(bytes.size()) > metadataCapacity) return false;
        std::memcpy(metadata, bytes.constData(), bytes.size());
        *metadataLength = bytes.size();
        return true;
    };
    try {
        (void)application();
        QJsonParseError parseError;
        const auto parsed = QJsonDocument::fromJson(QByteArray(input, inputLength), &parseError);
        if (parseError.error != QJsonParseError::NoError || !parsed.isObject())
            throw std::runtime_error("invalid input JSON");
        const auto request = parsed.object();
        const auto family = request.value("family").toString();
        if (!QFontDatabase::families().contains(family, Qt::CaseInsensitive))
            throw std::runtime_error("requested Qt font family is not installed");
        const auto text = request.value("text").toString();
        if (text.isEmpty()) throw std::runtime_error("empty text");
        const bool isVertical = request.value("case").toString() == "vertical-candidate";
        QImage image(800, 400, QImage::Format_RGBA8888);
        image.fill(Qt::white);
        QFont font(family);
        font.setPointSizeF(32.0 * 72.0 / image.logicalDpiY());
        QTextDocument doc;
        doc.setDocumentMargin(0);
        doc.setDefaultFont(font);
        doc.setPlainText(text);
        QTextCursor cursor(&doc);
        cursor.select(QTextCursor::Document);
        QTextCharFormat format;
        format.setFont(font);
        cursor.mergeCharFormat(format);
        QTextBlockFormat blockFormat;
        blockFormat.setAlignment(Qt::AlignLeft);
        blockFormat.setLineHeight(120, QTextBlockFormat::ProportionalHeight);
        cursor.mergeBlockFormat(blockFormat);
        const int english = text.indexOf("English");
        if (english >= 0) {
            cursor.setPosition(english);
            cursor.setPosition(english + 7, QTextCursor::KeepAnchor);
            QTextCharFormat rich;
            rich.setFontWeight(QFont::Bold);
            rich.setFontUnderline(true);
            rich.setForeground(QColor(180, 25, 40));
            cursor.mergeCharFormat(rich);
        }
        doc.setTextWidth(540);
        (void)doc.size();
        QPainter painter(&image);
        painter.setRenderHint(QPainter::TextAntialiasing);
        painter.setRenderHint(QPainter::Antialiasing);
        painter.translate(isVertical ? 550 : 70, isVertical ? 28 : 35);
        if (request.value("case").toString() == "rotation") painter.rotate(25);
        QJsonArray verticalGeometry;
        if (isVertical) verticalGeometry = vertical(doc, painter, font);
        else {
            QAbstractTextDocumentLayout::PaintContext context;
            context.palette.setColor(QPalette::Text, QColor(20, 40, 130));
            doc.documentLayout()->draw(&painter, context);
        }
        painter.end();
        QJsonArray lines, families;
        for (auto block = doc.begin(); block.isValid(); block = block.next()) {
            const auto *layout = block.layout();
            for (int i = 0; i < layout->lineCount(); ++i) {
                const auto line = layout->lineAt(i);
                lines.append(QJsonObject{{"start_utf16", block.position() + line.textStart()},
                    {"length_utf16", line.textLength()}, {"width", line.naturalTextWidth()},
                    {"ascent", line.ascent()}, {"descent", line.descent()}, {"height", line.height()},
                    {"y", layout->position().y() + line.y()}});
            }
            for (const auto &run : layout->glyphRuns(0, block.length() - 1))
                if (!families.contains(run.rawFont().familyName())) families.append(run.rawFont().familyName());
        }
#ifdef _MSC_VER
        const QString compiler = QStringLiteral("Clang MSVC-compatible ABI: ") + QStringLiteral(__clang_version__);
#else
        const QString compiler = QStringLiteral("LLVM-mingw UCRT: ") + QStringLiteral(__clang_version__);
#endif
        QJsonObject result{{"case", request.value("case")}, {"text", text}, {"family", family},
            {"resolved_families", families}, {"lines", lines.size()}, {"line_geometry", lines},
            {"vertical_geometry", verticalGeometry}, {"qt_version", qVersion()}, {"qt_dpi", image.logicalDpiY()},
            {"compiler", compiler}};
        const auto bytes = QJsonDocument(result).toJson(QJsonDocument::Compact);
        if (!copyMetadata(bytes)) return 3;
        std::memcpy(rgba, image.constBits(), rgbaLength);
        return 0;
    } catch (const std::exception &error) {
        copyMetadata(QByteArray(error.what()));
        return 1;
    } catch (...) {
        copyMetadata(QByteArray("unknown native Qt exception"));
        return 1;
    }
}
