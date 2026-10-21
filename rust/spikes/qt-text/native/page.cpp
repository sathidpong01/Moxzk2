// Included by bridge.cpp so the primitive and page path share one application lifetime.
#include "page_text.hpp"
#include <QtGui/QInputMethodEvent>
#include <utility>
class PageTextItem final : public QGraphicsTextItem {
public:
    QJsonArray outlines;
    std::function<void(bool)> compositionCallback;
    void inputMethodEvent(QInputMethodEvent *event) override {
        if (compositionCallback) compositionCallback(!event->preeditString().isEmpty());
        QGraphicsTextItem::inputMethodEvent(event);
    }
    void paint(QPainter *painter, const QStyleOptionGraphicsItem *option, QWidget *widget) override {
        painter->save();
        painter->setRenderHint(QPainter::Antialiasing, true);
        for (const auto &value : outlines) {
            const auto outline = value.toObject();
            const double width = outline.value("width").toDouble();
            if (width <= 0) continue;
            std::unique_ptr<QTextDocument> copy(document()->clone());
            copy->setDocumentMargin(document()->documentMargin());
            copy->setDefaultFont(document()->defaultFont());
            copy->setDefaultTextOption(document()->defaultTextOption());
            copy->setPageSize(document()->pageSize());
            copy->setTextWidth(document()->textWidth());
            if (auto *source=dynamic_cast<SavedVertical::Layout *>(document()->documentLayout())) {
                auto *layout=new SavedVertical::Layout(copy.get(),source->spacing);
                copy->setDocumentLayout(layout);
                layout->setSize(source->maxWidth,source->maxHeight);
            }
            QTextCursor cursor(copy.get());
            cursor.select(QTextCursor::Document);
            QTextCharFormat clear;
            clear.setForeground(QColor(0, 0, 0, 0));
            clear.setBackground(QBrush(Qt::NoBrush));
            clear.setTextOutline(QPen(Qt::NoPen));
            cursor.mergeCharFormat(clear);
            cursor.setPosition(outline.value("start").toInt());
            cursor.setPosition(outline.value("end").toInt(), QTextCursor::KeepAnchor);
            QPen pen(QColor(outline.value("color").toString()));
            pen.setWidthF(width * 2);
            pen.setJoinStyle(Qt::RoundJoin);
            pen.setCapStyle(Qt::RoundCap);
            QTextCharFormat stroke;
            stroke.setTextOutline(pen);
            cursor.mergeCharFormat(stroke);
            copy->drawContents(painter);
        }
        painter->restore();
        QGraphicsTextItem::paint(painter, option, widget);
    }
};

static double pageNumber(const QJsonObject &state, const char *key, double fallback) {
    const auto value = state.value(key);
    if (value.isUndefined() || value.isNull()) return fallback;
    if (!value.isDouble() || !std::isfinite(value.toDouble()) || std::abs(value.toDouble()) > 1000000)
        throw std::runtime_error("invalid or excessive text geometry/style number");
    return value.toDouble();
}

static QPointF pagePoint(const QJsonValue &value, QPointF fallback = {}) {
    if (value.isUndefined() || value.isNull()) return fallback;
    const auto point = value.toArray();
    if (point.size() != 2 || !point[0].isDouble() || !point[1].isDouble() ||
        !std::isfinite(point[0].toDouble()) || !std::isfinite(point[1].toDouble()) ||
        std::abs(point[0].toDouble()) > 1000000 || std::abs(point[1].toDouble()) > 1000000)
        throw std::runtime_error("invalid position/origin");
    return {point[0].toDouble(), point[1].toDouble()};
}

namespace MoxzkPage {
void setOutlines(QGraphicsTextItem *base, const QJsonArray &outlines) {
    auto *item = dynamic_cast<PageTextItem *>(base);
    if (!item) throw std::runtime_error("invalid page text item");
    if (outlines.size() > 4096) throw std::runtime_error("excessive outline count");
    for (const auto &outlineValue : outlines) {
        if (!outlineValue.isObject()) throw std::runtime_error("invalid outline");
        const auto outline = outlineValue.toObject();
        const int start = outline.value("start").toInt(-1), end = outline.value("end").toInt(-1);
        if (start < 0 || end < start || end >= item->document()->characterCount())
            throw std::runtime_error("invalid UTF-16 outline range");
        const auto plain = item->toPlainText();
        if ((start < plain.size() && plain[start].isLowSurrogate()) ||
            (end < plain.size() && plain[end].isLowSurrogate()))
            throw std::runtime_error("outline range splits a UTF-16 surrogate pair");
        (void)pageNumber(outline, "width", 0);
    }
    item->outlines = outlines;
    item->update();
}

void setCompositionCallback(QGraphicsTextItem *base, std::function<void(bool)> callback) {
    auto *item = dynamic_cast<PageTextItem *>(base);
    if (!item) throw std::runtime_error("invalid page text item");
    item->compositionCallback = std::move(callback);
}

QGraphicsTextItem *createTextItem(const QJsonObject &state) {
    const auto text = state.value("text").toString();
    if (text.size() > 1000000) throw std::runtime_error("excessive text length");
    std::unique_ptr<PageTextItem> item(new PageTextItem);
    // Match the retained constructor's initial plain document and origin before applying saved text.
    item->setPlainText(text);
    item->setTransformOriginPoint(item->boundingRect().center());
    item->setCacheMode(QGraphicsItem::DeviceCoordinateCache);
    auto option = item->document()->defaultTextOption();
    const int direction = state.value("direction").toInt();
    if(direction<0 || direction>2)throw std::runtime_error("invalid text direction");
    option.setTextDirection(Qt::LayoutDirection(direction));
    item->document()->setDefaultTextOption(option);
    static const QRegularExpression html("<(div|span|p|br|html|body|style)[^>]*>", QRegularExpression::CaseInsensitiveOption);
    if (html.match(text).hasMatch()) item->setHtml(text);
    else {
        QFont font(state.value("font_family").toString().trimmed());
        if (font.family().isEmpty()) font = QApplication::font();
        font.setPointSizeF(std::max(1.0, pageNumber(state, "font_size", 20)));
        font.setBold(state.value("bold").toBool());
        font.setItalic(state.value("italic").toBool());
        font.setUnderline(state.value("underline").toBool());
        item->document()->setDefaultFont(font);
        QTextCursor cursor(item->document());
        cursor.select(QTextCursor::Document);
        QTextCharFormat format;
        format.setFont(font);
        cursor.mergeCharFormat(format);
        QTextBlockFormat block;
        block.setLineHeight(pageNumber(state, "line_spacing", 1.2) * 100, QTextBlockFormat::ProportionalHeight);
        block.setAlignment(Qt::Alignment(state.value("alignment").toInt(Qt::AlignCenter)));
        cursor.mergeBlockFormat(block);
        item->setTextWidth(item->document()->size().width());
    }
    if (!state.value("width").isNull() && !state.value("width").isUndefined())
        item->setTextWidth(pageNumber(state, "width", -1));
    if (state.value("vertical").toBool()) {
        auto *layout=new SavedVertical::Layout(item->document(),pageNumber(state,"line_spacing",1.2));
        item->document()->setDocumentLayout(layout);
        item->setTransformOriginPoint(item->boundingRect().center());
        if (!state.value("width").isNull() && !state.value("width").isUndefined() &&
            !state.value("height").isNull() && !state.value("height").isUndefined())
            layout->setSize(pageNumber(state,"width",0),pageNumber(state,"height",0));
        item->setTransformOriginPoint(item->boundingRect().center());
    }
    if (state.value("text_color").isString())
        item->setDefaultTextColor(QColor(state.value("text_color").toString()));
    item->setPos(pagePoint(state.value("position")));
    item->setRotation(pageNumber(state, "rotation", 0));
    item->setScale(pageNumber(state, "scale", 1));
    item->setZValue(pageNumber(state, "z_value", 1));
    if (state.value("transform_origin").isArray())
        item->setTransformOriginPoint(pagePoint(state.value("transform_origin")));
    setOutlines(item.get(), state.value("selection_outlines").toArray());
    return item.release();
}
}

static QPainterPath repairPath(const QString &text) {
    const auto tokens = text.split(QRegularExpression("\\s+"), Qt::SkipEmptyParts);
    if (tokens.size() > 500000) throw std::runtime_error("excessive repair path");
    QPainterPath path;
    qsizetype index = 0;
    auto number = [&]() {
        if (index >= tokens.size()) throw std::runtime_error("truncated repair path");
        bool ok;
        const double value = tokens[index++].toDouble(&ok);
        if (!ok || !std::isfinite(value) || std::abs(value) > 1000000)
            throw std::runtime_error("invalid repair coordinate");
        return value;
    };
    while (index < tokens.size()) {
        const auto command = tokens[index++];
        if (command == "M" || command == "L") {
            const double x = number(), y = number();
            if (command == "M") path.moveTo(x, y); else path.lineTo(x, y);
        } else if (command == "C") {
            const double x1 = number(), y1 = number(), x2 = number(), y2 = number(), x3 = number(), y3 = number();
            path.cubicTo(x1, y1, x2, y2, x3, y3);
        } else throw std::runtime_error("unsupported repair path command");
    }
    return path;
}

extern "C" __declspec(dllexport) int moxzk_qt_compose(
    const char *input, size_t inputLength, const unsigned char *background, size_t backgroundLength,
    unsigned char *rgba, size_t rgbaLength, char *metadata, size_t metadataCapacity,
    size_t *metadataLength) noexcept {
    if (!input || !background || !rgba || !metadata || !metadataLength ||
        inputLength > 8 * 1024 * 1024 || metadataCapacity < 2) return 2;
    *metadataLength = 0;
    auto report = [&](const QByteArray &bytes) {
        if (static_cast<size_t>(bytes.size()) > metadataCapacity) return false;
        std::memcpy(metadata, bytes.constData(), bytes.size());
        *metadataLength = bytes.size();
        return true;
    };
    try {
        QJsonParseError error;
        const auto parsed = QJsonDocument::fromJson(QByteArray(input, inputLength), &error);
        if (error.error != QJsonParseError::NoError || !parsed.isObject())
            throw std::runtime_error("invalid page JSON");
        const auto request = parsed.object();
        const int width = request.value("width").toInt(), height = request.value("height").toInt();
        if (width < 1 || height < 1 || width > 16384 || height > 16384 ||
            static_cast<size_t>(width) * height > 64000000)
            throw std::runtime_error("page dimensions exceed 64 megapixel limit");
        const size_t length = static_cast<size_t>(width) * height * 4;
        if (backgroundLength < length || backgroundLength > 512 * 1024 * 1024 || rgbaLength != length) return 2;
        const auto states = request.value("text_items_state");
        if (!states.isArray() || states.toArray().size() > 4096)
            throw std::runtime_error("invalid or excessive text_items_state");
        (void)application();
        QGraphicsScene scene;
        scene.setSceneRect(0, 0, width, height);
        const QImage artwork(background, width, height, width * 4, QImage::Format_RGBA8888);
        const auto artworkPixmap = QPixmap::fromImage(artwork);
        if (artworkPixmap.isNull()) throw std::runtime_error("background pixmap allocation failed");
        auto *artworkItem = scene.addPixmap(artworkPixmap);
        if (request.contains("patches") && !request.value("patches").isArray())
            throw std::runtime_error("patches must be an array");
        const auto patches = request.value("patches").toArray();
        if (patches.size() > 4096) throw std::runtime_error("excessive patch count");
        for (const auto &value : patches) {
            if (!value.isObject()) throw std::runtime_error("patch must be an object");
            const auto patch = value.toObject();
            const int pw = patch.value("width").toInt(), ph = patch.value("height").toInt();
            const double offsetValue = patch.value("offset").toDouble(-1);
            if (!std::isfinite(offsetValue) || offsetValue < 0 || offsetValue > static_cast<double>(backgroundLength))
                throw std::runtime_error("invalid patch offset");
            const size_t offset = static_cast<size_t>(offsetValue);
            if (!std::isfinite(offsetValue) || pw < 1 || ph < 1 || pw > 16384 || ph > 16384 || offsetValue != static_cast<double>(offset) ||
                offset < length || offset > backgroundLength || static_cast<size_t>(pw) * ph * 4 > backgroundLength - offset)
                throw std::runtime_error("invalid patch buffer");
            QImage patchImage(background + offset, pw, ph, pw * 4, QImage::Format_RGBA8888);
            const auto pixmap = QPixmap::fromImage(patchImage);
            if (pixmap.isNull()) throw std::runtime_error("patch pixmap allocation failed");
            auto *item = new QGraphicsPixmapItem(pixmap, artworkItem);
            item->setPos(pagePoint(patch.value("position")));
            item->setZValue(0.5);
        }
        if (request.contains("brush_strokes") && !request.value("brush_strokes").isArray())
            throw std::runtime_error("brush_strokes must be an array");
        const auto strokes = request.value("brush_strokes").toArray();
        if (strokes.size() > 4096) throw std::runtime_error("excessive repair count");
        for (qsizetype i = strokes.size(); i > 0; --i) {
            if (!strokes[i - 1].isObject()) throw std::runtime_error("stroke must be an object");
            const auto stroke = strokes[i - 1].toObject();
            if (stroke.value("kind").toString() != "repair") continue;
            QPen pen(QColor(stroke.value("pen").toString()));
            const double strokeWidth = pageNumber(stroke, "width", 1);
            if (strokeWidth < 0) throw std::runtime_error("negative repair pen width");
            pen.setWidthF(strokeWidth);
            pen.setCapStyle(Qt::RoundCap);
            pen.setJoinStyle(Qt::RoundJoin);
            scene.addPath(repairPath(stroke.value("path").toString()), pen)->setZValue(0.7);
        }
        QJsonArray geometry;
        for (const auto &value : states.toArray()) {
            if (!value.isObject()) throw std::runtime_error("text state must be an object");
            const auto state = value.toObject();
            std::unique_ptr<QGraphicsTextItem> item(MoxzkPage::createTextItem(state));
            QJsonArray families;
            (void)item->document()->size();
            int textUnits=0,layoutUnits=0;
            for (auto block = item->document()->begin(); block.isValid(); block = block.next()) {
                textUnits+=block.length()-1;
                for(int line=0;line<block.layout()->lineCount();++line)layoutUnits+=block.layout()->lineAt(line).textLength();
                for (const auto &run : block.layout()->glyphRuns(0, block.length() - 1))
                    if (!families.contains(run.rawFont().familyName())) families.append(run.rawFont().familyName());
            }
            geometry.append(QJsonObject{{"object_id", state.value("object_id")},
                {"plain_text",item->toPlainText()},
                {"text_utf16_units",textUnits},{"layout_utf16_units",layoutUnits},
                {"bounds", rect(item->boundingRect())}, {"scene_bounds", rect(item->sceneBoundingRect())},
                {"requested_family", state.value("font_family")}, {"resolved_families", families},
                {"requested_family_installed", QFontDatabase::families().contains(state.value("font_family").toString(), Qt::CaseInsensitive)}});
            scene.addItem(item.release());
        }
        QImage image(width, height, QImage::Format_ARGB32);
        if (image.isNull()) throw std::runtime_error("page raster allocation failed");
        image.fill(Qt::transparent);
        QPainter painter(&image);
        painter.setRenderHint(QPainter::Antialiasing);
        painter.setRenderHint(QPainter::TextAntialiasing);
        painter.setRenderHint(QPainter::SmoothPixmapTransform);
        scene.render(&painter);
        painter.end();
        image = image.convertToFormat(QImage::Format_RGBA8888);
        if (image.isNull()) throw std::runtime_error("RGBA conversion allocation failed");
        const auto result = QJsonDocument(QJsonObject{{"qt_version", qVersion()}, {"items", geometry},
            {"patches", patches.size()}, {"repair_strokes", strokes.size()}}).toJson(QJsonDocument::Compact);
        if (!report(result)) return 3;
        std::memcpy(rgba, image.constBits(), length);
        return 0;
    } catch (const std::exception &error) { report(QByteArray(error.what())); return 1; }
    catch (...) { report("unknown native page exception"); return 1; }
}
