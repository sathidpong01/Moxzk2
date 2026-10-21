// Retained fixed-size manual translation flow: render.py and TextBlockItem.set_plain_text.
namespace Translation {
static constexpr int maxText = 16384, maxParts = 4096;

static bool whitespace(QChar c) {
    // Python str.split/strip also treats the four information separators as whitespace.
    return c.isSpace() || (c.unicode() >= 0x1c && c.unicode() <= 0x1f);
}
static QString trim(const QString &text, bool left, bool right) {
    int first = 0, last = text.size();
    if (left) while (first < last && whitespace(text[first])) ++first;
    if (right) while (last > first && whitespace(text[last - 1])) --last;
    return text.mid(first, last - first);
}
static QString normalized(QString text) {
    return text.replace("\r\n", "\n").replace('\r', '\n');
}
template<class Measure> static QString ordinary(const QString &text, Measure measure, double side) {
    QStringList words, lines;
    int start = 0;
    for (int i = 0; i <= text.size(); ++i) {
        if (i == text.size() || whitespace(text[i])) {
            if (i > start) words.append(text.mid(start, i - start));
            start = i + 1;
        }
    }
    if (words.size() > maxParts) throw std::runtime_error("excessive translation word count");
    int next = 0;
    while (next < words.size()) {
        QString line;
        while (next < words.size()) {
            const auto word = words[next];
            const auto candidate = line.isEmpty() ? word : line + ' ' + word;
            if (measure(candidate) <= side) { line = candidate; ++next; continue; }
            int split = -1;
            for (int i = 1; i < word.size() - 1; ++i) {
                if (word[i] != '-') continue;
                const auto prefix = word.left(i + 1);
                if (measure(line.isEmpty() ? prefix : line + ' ' + prefix) <= side) split = i;
            }
            if (split >= 0) {
                const auto prefix = word.left(split + 1);
                line = line.isEmpty() ? prefix : line + ' ' + prefix;
                words[next] = word.mid(split + 1);
                break;
            }
            if (line.isEmpty()) line = words[next++];
            break;
        }
        lines.append(line);
    }
    return lines.join('\n');
}
template<class Measure> static QString noSpace(const QString &text, Measure measure, double side) {
    QStringList paragraphs;
    for (const auto &paragraph : normalized(text).split('\n')) {
        QStringList lines;
        QString line;
        for (const auto point : paragraph.toUcs4()) {
            if (point == ' ') continue;
            const char32_t scalar = point;
            const auto character = QString::fromUcs4(&scalar, 1);
            const auto candidate = line + character;
            if (line.isEmpty() || measure(candidate) <= side) line = candidate;
            else { lines.append(line); line = character; }
        }
        if (!line.isEmpty()) lines.append(line);
        paragraphs.append(lines.join('\n'));
    }
    return paragraphs.join('\n');
}
template<class Measure> static QString thai(const QJsonArray &paragraphs, Measure measure, double side) {
    QStringList wrapped;
    for (const auto &paragraph : paragraphs) {
        QStringList lines;
        QString line;
        for (const auto &value : paragraph.toArray()) {
            const auto token = value.toString(), candidate = line + token;
            if (line.isEmpty() || measure(candidate) <= side) line = candidate;
            else { lines.append(trim(line, false, true)); line = trim(token, true, false); }
        }
        if (!line.isEmpty()) lines.append(trim(line, false, true));
        wrapped.append(lines.join('\n'));
    }
    return wrapped.join('\n');
}
static void checkWrapPolicies() {
    static const bool checked = [] {
        auto measure = [](const QString &s) { return double(s.toUcs4().size()); };
        if (ordinary("  ab-cd-ef gh\n ij  ", measure, 6) != "ab-cd-\nef gh\nij" ||
            ordinary("unbroken", measure, 2) != "unbroken" ||
            noSpace(QString::fromUtf8("甲 乙\r\n丙😀丁"), measure, 2) != QString::fromUtf8("甲乙\n丙😀\n丁") ||
            thai(QJsonArray{QJsonArray{"ab", " ", "cd"}, QJsonArray{}}, measure, 3) != "ab\ncd\n")
            throw std::logic_error("translation wrap policy self-check failed");
        return true;
    }();
    (void)checked;
}
static QJsonObject prepare(const QJsonObject &request) {
    checkWrapPolicies();
    if (!request.value("item").isObject() || !request.value("translation").isString() ||
        !request.value("language").isString()) throw std::runtime_error("translation needs item, translation and language");
    auto state = request.value("item").toObject();
    const auto text = request.value("translation").toString();
    if (text.toUtf8().size() > maxText || request.value("language").toString().size() > 64)
        throw std::runtime_error("excessive translation text or language");
    if (!state.value("text").isString() || state.value("text").toString().size() > 1000000)
        throw std::runtime_error("invalid or excessive stored text");
    const double width = pageNumber(state, "width", -1), height = pageNumber(state, "height", -1);
    const double size = pageNumber(state, "font_size", 20), spacing = pageNumber(state, "line_spacing", 1.2);
    const double outlineWidth = pageNumber(state, "outline_width", 0);
    if (width <= 0 || height <= 0 || size < 1 || size > 10000 || spacing < 0 || spacing > 100 ||
        outlineWidth < 0 || outlineWidth > 10000) throw std::runtime_error("invalid translation geometry or style");
    const int alignment = state.value("alignment").toInt(Qt::AlignCenter), direction = state.value("direction").toInt();
    if ((alignment != 1 && alignment != 2 && alignment != 4) || direction < 0 || direction > 2)
        throw std::runtime_error("invalid translation alignment or direction");
    if (!state.value("font_family").isString() || state.value("font_family").toString().size() > 256)
        throw std::runtime_error("invalid translation font family");
    const QColor color(state.value("text_color").toString());
    if (!color.isValid()) throw std::runtime_error("invalid translation text color");
    const auto outlineColor = state.value("outline_color");
    const bool outlined = outlineColor.isString() && !outlineColor.toString().isEmpty();
    if (outlined && !QColor(outlineColor.toString()).isValid()) throw std::runtime_error("invalid translation outline color");
    if (!outlineColor.isNull() && !outlineColor.isUndefined() && !outlineColor.isString())
        throw std::runtime_error("invalid translation outline color");
    (void)pagePoint(state.value("transform_origin"));
    const bool vertical = state.value("vertical").toBool();
    auto family = state.value("font_family").toString().trimmed();
    if (family.isEmpty()) family = QApplication::font().family();
    QFont font(family);
    font.setPointSizeF(size);
    font.setBold(state.value("bold").toBool());
    font.setItalic(state.value("italic").toBool());
    font.setUnderline(state.value("underline").toBool());
    const auto language = request.value("language").toString().toLower();
    const bool isThai = language.startsWith("th");
    QJsonArray tokens;
    if (isThai) {
        if (!request.value("thai_tokens").isArray())
            throw std::runtime_error("Thai translation requires verified newmm paragraph tokens; native segmentation is unavailable");
        tokens = request.value("thai_tokens").toArray();
        const auto paragraphs = normalized(text).split('\n');
        if (tokens.size() != paragraphs.size() || tokens.size() > maxParts)
            throw std::runtime_error("Thai token paragraph count does not match normalized translation");
        int count = 0;
        for (int i = 0; i < tokens.size(); ++i) {
            if (!tokens[i].isArray()) throw std::runtime_error("Thai paragraph tokens must be an array");
            QString joined;
            for (const auto &token : tokens[i].toArray()) {
                if (!token.isString() || token.toString().isEmpty() || ++count > maxParts)
                    throw std::runtime_error("invalid or excessive Thai tokens");
                joined += token.toString();
                if (joined.size() > maxText) throw std::runtime_error("excessive Thai token text");
            }
            if (joined != paragraphs[i]) throw std::runtime_error("Thai tokens do not reproduce normalized translation exactly");
        }
    }
    if (normalized(text).count('\n') >= maxParts) throw std::runtime_error("excessive translation paragraph count");
    auto metrics = [&](const QString &candidate) {
        QTextDocument doc;
        doc.setDefaultFont(font);
        doc.setPlainText(candidate);
        QTextOption option;
        option.setTextDirection(Qt::LayoutDirection(direction));
        doc.setDefaultTextOption(option);
        if (vertical) {
            auto *layout = new SavedVertical::Layout(&doc, spacing);
            doc.setDocumentLayout(layout);
            layout->updateLayout();
        } else {
            QTextCursor cursor(&doc);
            cursor.select(QTextCursor::Document);
            QTextBlockFormat block;
            block.setLineHeight(spacing * 100, QTextBlockFormat::ProportionalHeight);
            block.setAlignment(Qt::Alignment(alignment));
            cursor.mergeBlockFormat(block);
        }
        return doc.size();
    };
    size_t measuredUnits = 0;
    auto measure = [&](const QString &candidate) {
        measuredUnits += candidate.size();
        if (measuredUnits > 4 * 1024 * 1024) throw std::runtime_error("translation measurement work limit exceeded");
        const auto measured = metrics(candidate);
        return (vertical ? measured.height() : measured.width()) + 2 * outlineWidth;
    };
    const double side = vertical ? height : width;
    const auto wrapped = isThai ? thai(tokens, measure, side) :
        (language.contains("zh") || language.contains("ja") || language.contains("th")) ? noSpace(text, measure, side) : ordinary(text, measure, side);
    const auto measured = metrics(wrapped);
    if (!std::isfinite(measured.width()) || !std::isfinite(measured.height())) throw std::runtime_error("nonfinite translation metrics");

    // QTextDocument replacement retains the loaded insertion format (including inline color).
    QGraphicsTextItem item;
    auto *doc = item.document();
    const auto previous = state.value("text").toString();
    static const QRegularExpression html("<(div|span|p|br|html|body|style)[^>]*>", QRegularExpression::CaseInsensitiveOption);
    if(html.match(previous).hasMatch()) item.setHtml(previous);
    else item.setPlainText(previous);
    auto insertion=item.textCursor(); insertion.movePosition(QTextCursor::End); item.setTextCursor(insertion);
    auto option = doc->defaultTextOption();
    option.setTextDirection(Qt::LayoutDirection(direction));
    doc->setDefaultTextOption(option);
    item.setPlainText(wrapped); // Translation is always literal, including HTML-looking content.
    QFont base(family);
    base.setPointSizeF(size);
    doc->setDefaultFont(base);
    QTextCursor cursor(doc);
    cursor.select(QTextCursor::Document);
    QTextCharFormat format;
    format.setFont(font);
    cursor.mergeCharFormat(format);
    item.setDefaultTextColor(color);
    QTextBlockFormat block;
    if (!vertical) block.setLineHeight(spacing * 100, QTextBlockFormat::ProportionalHeight);
    block.setAlignment(Qt::Alignment(alignment));
    cursor.mergeBlockFormat(block);
    // The retained setters change defaultFont only for family/size, not the style toggles.
    item.setTextWidth(width);
    const auto plain = item.toPlainText();
    const int end = doc->characterCount() - 1;
    if (state.contains("selection_outlines") && !state.value("selection_outlines").isArray())
        throw std::runtime_error("selection outlines must be an array");
    const auto oldOutlines = state.value("selection_outlines").toArray();
    if (oldOutlines.size() > maxParts) throw std::runtime_error("excessive translation outline count");
    QJsonArray outlines;
    for (const auto &value : oldOutlines) {
        if (!value.isObject()) throw std::runtime_error("invalid translation outline");
        const auto outline = value.toObject();
        const auto startValue = outline.value("start"), endValue = outline.value("end");
        const double startNumber = startValue.toDouble(-1), endNumber = endValue.toDouble(-1);
        if (!startValue.isDouble() || !endValue.isDouble() || startNumber != std::floor(startNumber) ||
            endNumber != std::floor(endNumber) || startNumber < 0 || endNumber < startNumber || endNumber > 1000000)
            throw std::runtime_error("invalid translation outline range");
        const int first = int(startNumber), last = int(endNumber);
        // contentsChanged refreshes full-document outlines before set_outline reapplies them.
        if (outline.value("type").toString() == "full_document" || (outlined && first == 0 && last == end)) continue;
        if (last > end || (first < plain.size() && plain[first].isLowSurrogate()) ||
            (last < plain.size() && plain[last].isLowSurrogate()))
            throw std::runtime_error("retained selection outline does not fit translated UTF-16 text");
        if (!QColor(outline.value("color").toString()).isValid() || pageNumber(outline, "width", -1) < 0)
            throw std::runtime_error("invalid translation outline style");
        outlines.append(outline);
    }
    if (outlined) outlines.append(QJsonObject{{"start", 0}, {"end", end}, {"color", outlineColor},
        {"width", outlineWidth}, {"type", "full_document"}});
    state.insert("text", doc->toHtml());
    state.insert("selection_outlines", outlines);
    state.insert("layout_overflow", measured.width() + 2 * outlineWidth > width || measured.height() + 2 * outlineWidth > height);
    state.insert("wrapped_plain", wrapped);
    state.insert("translation_metrics", QJsonObject{{"width", measured.width()}, {"height", measured.height()},
        {"width_with_outline", measured.width() + 2 * outlineWidth}, {"height_with_outline", measured.height() + 2 * outlineWidth},
        {"roi_width", width}, {"roi_height", height}, {"font_size", size}});
    return state;
}
}

extern "C" __declspec(dllexport) int moxzk_qt_prepare_translation(
    const char *input, size_t inputLength, char *output, size_t capacity, size_t *length) noexcept {
    if (!input || !output || !length || inputLength > 8 * 1024 * 1024 || capacity < 2) return 2;
    *length = 0;
    auto report = [&](const QByteArray &bytes) {
        if (static_cast<size_t>(bytes.size()) > capacity) return false;
        std::memcpy(output, bytes.constData(), bytes.size());
        *length = bytes.size();
        return true;
    };
    try {
        (void)application();
        QJsonParseError error;
        const auto parsed = QJsonDocument::fromJson(QByteArray(input, inputLength), &error);
        if (error.error != QJsonParseError::NoError || !parsed.isObject()) throw std::runtime_error("invalid translation JSON");
        const auto bytes = QJsonDocument(Translation::prepare(parsed.object())).toJson(QJsonDocument::Compact);
        if (!report(bytes)) return 3;
        return 0;
    } catch (const std::exception &error) { report(error.what()); return 1; }
    catch (...) { report("unknown translation exception"); return 1; }
}
