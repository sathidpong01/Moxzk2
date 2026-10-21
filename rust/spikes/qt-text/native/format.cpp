// Retained TextBlockItem setters: mutate a private document and publish one complete item.
static QJsonObject formatItem(const QJsonObject &request) {
    if (!request.value("item").isObject() || !request.value("changes").isArray())
        throw std::runtime_error("format request needs item and changes");
    auto state = request.value("item").toObject();
    if (!state.value("text").isString() || state.value("text").toString().size() > 1000000)
        throw std::runtime_error("invalid or excessive stored text");
    const auto changes = request.value("changes").toArray();
    if (changes.size() > 64) throw std::runtime_error("excessive format changes");
    auto number = [](const QJsonValue &v, double minimum, double maximum) {
        const double n = v.toDouble(-1);
        if (!v.isDouble() || !std::isfinite(n) || n < minimum || n > maximum)
            throw std::runtime_error("invalid format number");
        return n;
    };
    // Validate every change before applying the first setter.
    for (const auto &value : changes) {
        if (!value.isObject()) throw std::runtime_error("format change must be object");
        const auto c = value.toObject();
        const auto kind = c.value("kind").toString();
        if (kind == "font") {
            if (!c.value("family").isString() || c.value("family").toString().size() > 256)
                throw std::runtime_error("invalid font family");
            number(c.value("size"), 1, 10000);
        } else if (kind == "size") number(c.value("value"), 1, 10000);
        else if (kind == "line_spacing") number(c.value("value"), 0, 100);
        else if (kind == "bold" || kind == "italic" || kind == "underline") {
            if (!c.value("value").isBool()) throw std::runtime_error("format toggle must be bool");
        } else if (kind == "color") {
            if (!c.value("value").isString() || !QColor(c.value("value").toString()).isValid())
                throw std::runtime_error("invalid format color");
        } else if (kind == "alignment") {
            const auto n = number(c.value("value"), 1, 4);
            if (n != 1 && n != 2 && n != 4) throw std::runtime_error("unsupported alignment");
        } else if (kind == "direction") {
            const auto n = number(c.value("value"), 0, 2);
            if (n != std::floor(n)) throw std::runtime_error("invalid direction");
        } else if (kind == "outline" || kind == "font_manual") {
            if (!c.value("value").isBool()) throw std::runtime_error("format toggle must be bool");
        } else if (kind == "outline_color") {
            if (!c.value("value").isString() || !QColor(c.value("value").toString()).isValid())
                throw std::runtime_error("invalid format color");
        } else if (kind == "outline_width") {
            number(c.value("value"), 0.0, 100);
        } else throw std::runtime_error("unsupported format change");
    }
    QGraphicsTextItem item;
    auto *doc = item.document();
    auto option = doc->defaultTextOption();
    option.setTextDirection(Qt::LayoutDirection(state.value("direction").toInt()));
    doc->setDefaultTextOption(option);
    const auto text = state.value("text").toString();
    static const QRegularExpression html("<(div|span|p|br|html|body|style)[^>]*>", QRegularExpression::CaseInsensitiveOption);
    if (html.match(text).hasMatch()) item.setHtml(text);
    else {
        item.setPlainText(text);
        QFont font(state.value("font_family").toString().trimmed());
        if (font.family().isEmpty()) font = QApplication::font();
        font.setPointSizeF(std::max(1.0, pageNumber(state, "font_size", 20)));
        font.setBold(state.value("bold").toBool());
        font.setItalic(state.value("italic").toBool());
        font.setUnderline(state.value("underline").toBool());
        doc->setDefaultFont(font);
        QTextCursor cursor(doc);
        cursor.select(QTextCursor::Document);
        QTextCharFormat cf;
        cf.setFont(font);
        cursor.mergeCharFormat(cf);
        QTextBlockFormat bf;
        bf.setAlignment(Qt::Alignment(state.value("alignment").toInt(Qt::AlignCenter)));
        bf.setLineHeight(pageNumber(state, "line_spacing", 1.2) * 100, QTextBlockFormat::ProportionalHeight);
        cursor.mergeBlockFormat(bf);
    }
    if (state.value("text_color").isString()) item.setDefaultTextColor(QColor(state.value("text_color").toString()));
    QTextCursor cursor(doc);
    // Retained load applies set_color, which clears selection and moves to the end.
    cursor.movePosition(QTextCursor::End);
    const auto selection = request.value("selection_utf16");
    if (!selection.isNull() && !selection.isUndefined()) {
        const auto range = selection.toArray();
        if (range.size() != 2) throw std::runtime_error("selection needs two UTF-16 positions");
        const int start = static_cast<int>(number(range[0], 0, doc->characterCount() - 1));
        const int end = static_cast<int>(number(range[1], 0, doc->characterCount() - 1));
        const auto plain = doc->toPlainText();
        if (range[0].toDouble() != start || range[1].toDouble() != end || end < start ||
            (start < plain.size() && plain[start].isLowSurrogate()) || (end < plain.size() && plain[end].isLowSurrogate()))
            throw std::runtime_error("invalid UTF-16 selection or split surrogate");
        cursor.setPosition(start);
        cursor.setPosition(end, QTextCursor::KeepAnchor);
    }
    for (const auto &value : changes) {
        const auto c = value.toObject();
        const auto kind = c.value("kind").toString();
        const auto v = c.value("value");
        const bool selected = cursor.hasSelection();
        if (kind == "font_manual") {
            state.insert("font_manual", v.toBool());
            continue;
        }
        if (kind == "outline" || kind == "outline_color" || kind == "outline_width") {
            QJsonArray outlines = state.value("selection_outlines").toArray();
            if (kind == "outline") {
                const bool enabled = v.toBool();
                if (selected) {
                    const int start = cursor.selectionStart();
                    const int end = cursor.selectionEnd();
                    QJsonArray nextOutlines;
                    for (const auto &ov : outlines) {
                        const auto o = ov.toObject();
                        if (enabled && o.value("start").toInt() == start && o.value("end").toInt() == end) {
                            continue;
                        }
                        if (!enabled && o.value("start").toInt() <= start && o.value("end").toInt() >= end) {
                            continue;
                        }
                        nextOutlines.append(ov);
                    }
                    if (enabled) {
                        QString color = state.value("outline_color").isString() ? state.value("outline_color").toString() : QString("#ffffff");
                        if (!QColor(color).isValid()) color = "#ffffff";
                        double w = state.value("outline_width").toDouble(1.0);
                        if (w <= 0) w = 1.0;
                        nextOutlines.append(QJsonObject{
                            {"start", start},
                            {"end", end},
                            {"color", color},
                            {"width", w},
                            {"type", "selection"}
                        });
                    }
                    outlines = nextOutlines;
                } else {
                    state.insert("outline", enabled);
                    QJsonArray nextOutlines;
                    for (const auto &ov : outlines) {
                        const auto o = ov.toObject();
                        const QString type = o.value("type").toString();
                        if (type == "full_document" || (o.value("start").toInt() == 0 && o.value("end").toInt() == std::max(0, doc->characterCount() - 1))) {
                            continue;
                        }
                        nextOutlines.append(ov);
                    }
                    if (enabled) {
                        QString color = state.value("outline_color").isString() ? state.value("outline_color").toString() : QString("#ffffff");
                        if (!QColor(color).isValid()) color = "#ffffff";
                        double w = state.value("outline_width").toDouble(1.0);
                        if (w <= 0) w = 1.0;
                        state.insert("outline_color", color);
                        state.insert("outline_width", w);
                        nextOutlines.append(QJsonObject{
                            {"start", 0},
                            {"end", std::max(0, doc->characterCount() - 1)},
                            {"color", color},
                            {"width", w},
                            {"type", "full_document"}
                        });
                    }
                    outlines = nextOutlines;
                }
            } else if (kind == "outline_color") {
                const QString color = v.toString();
                if (selected) {
                    const int start = cursor.selectionStart();
                    const int end = cursor.selectionEnd();
                    QJsonArray nextOutlines;
                    double w = state.value("outline_width").toDouble(1.0);
                    if (w <= 0) w = 1.0;
                    for (const auto &ov : outlines) {
                        const auto o = ov.toObject();
                        if (o.value("start").toInt() == start && o.value("end").toInt() == end) {
                            w = o.value("width").toDouble(w);
                            continue;
                        }
                        nextOutlines.append(ov);
                    }
                    nextOutlines.append(QJsonObject{
                        {"start", start},
                        {"end", end},
                        {"color", color},
                        {"width", w},
                        {"type", "selection"}
                    });
                    outlines = nextOutlines;
                } else {
                    state.insert("outline_color", color);
                    QJsonArray nextOutlines;
                    double w = state.value("outline_width").toDouble(1.0);
                    if (w <= 0) w = 1.0;
                    bool hadFull = false;
                    for (const auto &ov : outlines) {
                        const auto o = ov.toObject();
                        const QString type = o.value("type").toString();
                        if (type == "full_document" || (o.value("start").toInt() == 0 && o.value("end").toInt() == std::max(0, doc->characterCount() - 1))) {
                            w = o.value("width").toDouble(w);
                            hadFull = true;
                            continue;
                        }
                        nextOutlines.append(ov);
                    }
                    if (state.value("outline").toBool() || hadFull) {
                        state.insert("outline", true);
                        nextOutlines.append(QJsonObject{
                            {"start", 0},
                            {"end", std::max(0, doc->characterCount() - 1)},
                            {"color", color},
                            {"width", w},
                            {"type", "full_document"}
                        });
                    }
                    outlines = nextOutlines;
                }
            } else if (kind == "outline_width") {
                const double w = v.toDouble();
                if (selected) {
                    const int start = cursor.selectionStart();
                    const int end = cursor.selectionEnd();
                    QJsonArray nextOutlines;
                    QString color = state.value("outline_color").isString() ? state.value("outline_color").toString() : QString("#ffffff");
                    for (const auto &ov : outlines) {
                        const auto o = ov.toObject();
                        if (o.value("start").toInt() == start && o.value("end").toInt() == end) {
                            color = o.value("color").toString(color);
                            continue;
                        }
                        nextOutlines.append(ov);
                    }
                    nextOutlines.append(QJsonObject{
                        {"start", start},
                        {"end", end},
                        {"color", color},
                        {"width", w},
                        {"type", "selection"}
                    });
                    outlines = nextOutlines;
                } else {
                    state.insert("outline_width", w);
                    QJsonArray nextOutlines;
                    QString color = state.value("outline_color").isString() ? state.value("outline_color").toString() : QString("#ffffff");
                    bool hadFull = false;
                    for (const auto &ov : outlines) {
                        const auto o = ov.toObject();
                        const QString type = o.value("type").toString();
                        if (type == "full_document" || (o.value("start").toInt() == 0 && o.value("end").toInt() == std::max(0, doc->characterCount() - 1))) {
                            color = o.value("color").toString(color);
                            hadFull = true;
                            continue;
                        }
                        nextOutlines.append(ov);
                    }
                    if (state.value("outline").toBool() || hadFull) {
                        state.insert("outline", true);
                        nextOutlines.append(QJsonObject{
                            {"start", 0},
                            {"end", std::max(0, doc->characterCount() - 1)},
                            {"color", color},
                            {"width", w},
                            {"type", "full_document"}
                        });
                    }
                    outlines = nextOutlines;
                }
            }
            state.insert("selection_outlines", outlines);
            continue;
        }
        if (kind == "direction") {
            option = doc->defaultTextOption();
            option.setTextDirection(Qt::LayoutDirection(v.toInt()));
            doc->setDefaultTextOption(option);
            state.insert("direction", v);
            continue;
        }
        if (kind == "line_spacing") {
            if(!state.value("vertical").toBool()) {
                QTextCursor all(doc);
                all.select(QTextCursor::Document);
                QTextBlockFormat bf;
                bf.setLineHeight(v.toDouble() * 100, QTextBlockFormat::ProportionalHeight);
                all.mergeBlockFormat(bf);
            }
            state.insert("line_spacing", v);
            continue;
        }
        if (kind == "alignment") {
            auto bf = cursor.blockFormat();
            bf.setAlignment(Qt::Alignment(v.toInt()));
            if (selected) cursor.mergeBlockFormat(bf);
            else {
                QTextCursor all(doc);
                all.select(QTextCursor::Document);
                all.mergeBlockFormat(bf);
                state.insert("alignment", v);
            }
            continue;
        }
        if (kind == "font_manual") {
            state.insert("font_manual", v.toBool());
            continue;
        }
        QTextCharFormat cf;
        if (kind == "font") {
            auto family = c.value("family").toString().trimmed();
            if (family.isEmpty()) family = QApplication::font().family();
            QFont font(family);
            font.setPointSizeF(c.value("size").toDouble());
            cf.setFont(font);
            state.insert("font_manual", true);
            if (!selected) {
                doc->setDefaultFont(font);
                state.insert("font_family", c.value("family"));
                state.insert("font_size", c.value("size"));
            }
        } else if (kind == "size") {
            cf.setFontPointSize(v.toDouble());
            if (!selected) {
                auto font = doc->defaultFont();
                font.setPointSizeF(v.toDouble());
                doc->setDefaultFont(font);
                state.insert("font_size", v);
            }
        } else if (kind == "bold") cf.setFontWeight(v.toBool() ? QFont::Bold : QFont::Normal);
        else if (kind == "italic") cf.setFontItalic(v.toBool());
        else if (kind == "underline") cf.setFontUnderline(v.toBool());
        else if (kind == "color") cf.setForeground(QColor(v.toString()));
        if (!selected && kind != "font" && kind != "size") {
            state.insert(kind == "color" ? "text_color" : kind, kind == "color" ? QJsonValue(QColor(v.toString()).name(QColor::HexArgb)) : v);
        }
        // Whole-item colour changes only the default; retained HTML inline colours survive.
        if (selected || kind != "color") {
            if (!selected) cursor.select(QTextCursor::Document);
            cursor.mergeCharFormat(cf);
        } else item.setDefaultTextColor(QColor(v.toString()));
        cursor.clearSelection();
        cursor.movePosition(QTextCursor::End);
    }
    state.insert("text", doc->toHtml());
    return state;
}

extern "C" __declspec(dllexport) int moxzk_qt_format(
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
        if (error.error != QJsonParseError::NoError || !parsed.isObject()) throw std::runtime_error("invalid format JSON");
        const auto bytes = QJsonDocument(formatItem(parsed.object())).toJson(QJsonDocument::Compact);
        if (!report(bytes)) return 3;
        return 0;
    } catch (const std::exception &error) { report(error.what()); return 1; }
    catch (...) { report("unknown format exception"); return 1; }
}
