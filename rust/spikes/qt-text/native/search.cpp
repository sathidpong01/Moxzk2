// Included after format.cpp: use the retained item loader without publishing mutations.
static QString searchExpand(const QString &replacement, const QRegularExpressionMatch &match,
                            const QRegularExpression &pattern) {
    QString result;
    auto capture = [&](const QString &name) {
        bool numeric = false;
        const int index = name.toInt(&numeric);
        if (numeric) {
            if (index < 0 || index > pattern.captureCount())
                throw std::runtime_error("invalid replacement group number");
            return match.captured(index);
        }
        if (name.isEmpty() || !pattern.namedCaptureGroups().contains(name))
            throw std::runtime_error("unknown replacement group name");
        return match.captured(name);
    };
    for (qsizetype i = 0; i < replacement.size(); ++i) {
        const QChar ch = replacement[i];
        if (ch == '$' && i + 1 < replacement.size()) {
            const QChar next = replacement[i + 1];
            if (next == '$') { result += '$'; ++i; continue; }
            if (next == '&') { result += match.captured(0); ++i; continue; }
            if (next == '{') {
                const auto end = replacement.indexOf('}', i + 2);
                if (end < 0) throw std::runtime_error("unterminated replacement group");
                result += capture(replacement.mid(i + 2, end - i - 2)); i = end; continue;
            }
            if (next >= '0' && next <= '9') {
                auto end = i + 1;
                while (end < replacement.size() && replacement[end] >= '0' && replacement[end] <= '9') ++end;
                result += capture(replacement.mid(i + 1, end - i - 1)); i = end - 1; continue;
            }
        }
        if (ch != '\\') { result += ch; continue; }
        if (++i >= replacement.size()) throw std::runtime_error("trailing replacement backslash");
        const QChar escaped = replacement[i];
        if (escaped == 'g' && i + 1 < replacement.size() && replacement[i + 1] == '<') {
            const auto end = replacement.indexOf('>', i + 2);
            if (end < 0) throw std::runtime_error("unterminated replacement group");
            result += capture(replacement.mid(i + 2, end - i - 2)); i = end; continue;
        }
        if (escaped >= '0' && escaped <= '9') {
            const auto start = i;
            const bool octal = escaped == '0' || (i + 2 < replacement.size() &&
                escaped <= '7' && replacement[i + 1] >= '0' && replacement[i + 1] <= '7' &&
                replacement[i + 2] >= '0' && replacement[i + 2] <= '7');
            if (octal) {
                int value = escaped.unicode() - '0';
                for (int n = 1; n < 3 && i + 1 < replacement.size() &&
                     replacement[i + 1] >= '0' && replacement[i + 1] <= '7'; ++n)
                    value = value * 8 + replacement[++i].unicode() - '0';
                if (value > 255) throw std::runtime_error("replacement octal escape exceeds 255");
                result += QChar(value);
            } else {
                if (i + 1 < replacement.size() && replacement[i + 1] >= '0' && replacement[i + 1] <= '9') ++i;
                result += capture(replacement.mid(start, i - start + 1));
            }
            continue;
        }
        switch (escaped.unicode()) {
        case 'n': result += '\n'; break;
        case 'r': result += '\r'; break;
        case 't': result += '\t'; break;
        case 'f': result += '\f'; break;
        case 'v': result += QChar(11); break;
        case 'a': result += QChar(7); break;
        case 'b': result += QChar(8); break;
        case '\\': result += '\\'; break;
        default:
            if ((escaped >= 'a' && escaped <= 'z') || (escaped >= 'A' && escaped <= 'Z'))
                throw std::runtime_error("unsupported replacement escape");
            result += '\\'; result += escaped;
        }
    }
    return result;
}

static QString searchPreserveCase(const QString &matched, const QString &replacement) {
    if (matched.isEmpty() || replacement.isEmpty()) return replacement;
    bool lower = false, upper = false, title = true, previousCased = false;
    for (const auto c : matched) {
        const bool isUpper = c.isUpper() || c.category() == QChar::Letter_Titlecase;
        const bool cased = isUpper || c.isLower();
        lower |= c.isLower(); upper |= isUpper;
        if (cased && (previousCased ? !c.isLower() : !isUpper)) title = false;
        previousCased = cased;
    }
    if (lower && !upper) return replacement.toLower();
    if (upper && !lower) return replacement.toUpper();
    if (title && (lower || upper)) {
        QString result;
        previousCased = false;
        for (const auto c : replacement) {
            const bool cased = c.isUpper() || c.isLower() || c.category() == QChar::Letter_Titlecase;
            result += previousCased ? QString(c).toLower() : QString(c).toUpper();
            previousCased = cased;
        }
        return result;
    }
    return matched[0].isUpper() ? QString(replacement[0]).toUpper() + replacement.mid(1) : replacement;
}

static QJsonObject searchEvaluate(const QJsonObject &request) {
    const bool rich = request.value("item").isObject();
    if (rich == request.value("text").isString())
        throw std::runtime_error("search needs exactly one text or item");
    QTextDocument doc;
    QJsonArray outlines;
    QString plain;
    if (rich) {
        const auto item = formatItem(QJsonObject{{"item", request.value("item")}, {"changes", QJsonArray()}});
        doc.setHtml(item.value("text").toString());
        plain = doc.toPlainText();
        outlines = item.value("selection_outlines").toArray();
    } else plain = request.value("text").toString();
    const auto documentPlain = plain;
    QList<int> startPositions, endPositions;
    if (rich && request.contains("canonical_text")) {
        if (!request.value("canonical_text").isString()) throw std::runtime_error("canonical_text must be text");
        plain = request.value("canonical_text").toString();
        startPositions.resize(plain.size() + 1);
        endPositions.resize(plain.size() + 1);
        qsizetype a = 0, b = 0;
        while (a < plain.size() || b < documentPlain.size()) {
            const auto a0 = a, b0 = b;
            while (a < plain.size() && plain[a].isSpace()) ++a;
            while (b < documentPlain.size() && documentPlain[b].isSpace()) ++b;
            for (auto p = a0; p <= a; ++p) {
                const auto mapped = a == a0 ? b : b0 + (p - a0) * (b - b0) / (a - a0);
                startPositions[p] = static_cast<int>(mapped);
                endPositions[p] = static_cast<int>(mapped);
            }
            // An inserted line break belongs to neither neighboring canonical character.
            if (a == a0) endPositions[a] = static_cast<int>(b0);
            if (a == plain.size() && b == documentPlain.size()) break;
            if (a == plain.size() || b == documentPlain.size() || plain[a] != documentPlain[b])
                throw std::runtime_error("rendered and canonical text differ beyond whitespace");
            startPositions[a] = static_cast<int>(b);
            ++a; ++b;
            startPositions[a] = static_cast<int>(b);
            endPositions[a] = static_cast<int>(b);
        }
    }
    if (plain.toUtf8().size() > 1024 * 1024 || documentPlain.toUtf8().size() > 1024 * 1024)
        throw std::runtime_error("search text exceeds 1 MiB");
    QJsonObject result{{"plain_text", plain}, {"text", plain}, {"matches", QJsonArray()},
                       {"selection_outlines", outlines}, {"count", 0}};
    if (request.value("op").toString() == "plain") return result;
    if (!request.value("query").isString()) throw std::runtime_error("query must be text");
    auto query = request.value("query").toString().trimmed();
    if (query.isEmpty() || query.size() > 4096) throw std::runtime_error("query must contain 1–4096 characters");
    for (const auto *key : {"regex", "match_case", "whole_word", "preserve_case"})
        if (request.contains(key) && !request.value(key).isBool()) throw std::runtime_error("search option must be bool");
    const bool regex = request.value("regex").toBool();
    if (!regex) query = QRegularExpression::escape(query);
    // Python's Unicode word characters are letters/numbers/underscore, excluding marks.
    if (request.value("whole_word").toBool()) query = "(?<![\\p{L}\\p{N}_])(?:" + query + ")(?![\\p{L}\\p{N}_])";
    auto flags = QRegularExpression::UseUnicodePropertiesOption;
    QRegularExpression::PatternOptions options(flags);
    if (!request.value("match_case").toBool()) options |= QRegularExpression::CaseInsensitiveOption;
    QRegularExpression pattern("(*LIMIT_MATCH=100000)(*LIMIT_DEPTH=1000)" + query, options);
    if (!pattern.isValid()) throw std::runtime_error(pattern.errorString().toStdString());
    QList<QRegularExpressionMatch> matches;
    QJsonArray spans;
    auto iterator = pattern.globalMatch(plain);
    while (iterator.hasNext()) {
        // Qt 6.11 prefetches past the subject after a terminal empty match; it is not a search error.
        const auto pending = iterator.peekNext();
        if (pending.capturedLength() == 0 && pending.capturedStart() == plain.size()) break;
        const auto match = iterator.next();
        if (!match.isValid()) throw std::runtime_error("regex match limit or execution failure");
        if (match.capturedLength() == 0) continue;
        if (matches.size() == 10000) throw std::runtime_error("search exceeds 10000 results");
        const int canonicalStart = static_cast<int>(match.capturedStart());
        const int canonicalEnd = static_cast<int>(match.capturedEnd());
        const int documentStart = startPositions.isEmpty() ? canonicalStart : startPositions[canonicalStart];
        const int documentEnd = endPositions.isEmpty() ? canonicalEnd : endPositions[canonicalEnd];
        if (documentEnd < documentStart || documentStart < 0 ||
            documentEnd > (rich ? documentPlain.size() : plain.size()))
            throw std::runtime_error("canonical match has no rendered span");
        matches.append(match);
        spans.append(QJsonObject{{"start_utf16", canonicalStart}, {"end_utf16", canonicalEnd},
            {"document_start_utf16", documentStart}, {"document_end_utf16", documentEnd},
            {"matched", match.captured()}});
    }
    if (!iterator.isValid()) throw std::runtime_error("regex match limit or execution failure");
    result.insert("matches", spans);
    if (!request.contains("replacement")) return result;
    if (!request.value("replacement").isString()) throw std::runtime_error("replacement must be text");
    const auto replacement = request.value("replacement").toString();
    if (replacement.toUtf8().size() > 1024 * 1024) throw std::runtime_error("replacement exceeds 1 MiB");
    if (regex) (void)searchExpand(replacement, QRegularExpressionMatch(), pattern);
    int nth = -1;
    if (request.contains("nth")) {
        const auto n = request.value("nth").toDouble(-1);
        if (n < 0 || n != std::floor(n) || n > 10000) throw std::runtime_error("invalid replacement ordinal");
        nth = static_cast<int>(n);
    }
    QString changed = plain;
    int count = 0;
    for (qsizetype i = matches.size(); i-- > 0;) {
        if (nth >= 0 && i != nth) continue;
        const auto &match = matches[i];
        QString insert = regex ? searchExpand(replacement, match, pattern) : replacement;
        if (request.value("preserve_case").toBool()) insert = searchPreserveCase(match.captured(), insert);
        const int canonicalStart = static_cast<int>(match.capturedStart()), canonicalEnd = static_cast<int>(match.capturedEnd());
        const int start = startPositions.isEmpty() ? canonicalStart : startPositions[canonicalStart];
        const int end = endPositions.isEmpty() ? canonicalEnd : endPositions[canonicalEnd];
        if (end < start) throw std::runtime_error("canonical match has no rendered span");
        if (changed.size() - (canonicalEnd - canonicalStart) + insert.size() > 1024 * 1024)
            throw std::runtime_error("replacement output exceeds 1 MiB");
        changed.replace(canonicalStart, canonicalEnd - canonicalStart, insert);
        if (rich) {
            QTextCursor cursor(&doc);
            cursor.setPosition(start);
            cursor.movePosition(QTextCursor::NextCharacter, QTextCursor::KeepAnchor);
            const auto format = cursor.charFormat();
            cursor.setPosition(start);
            cursor.setPosition(end, QTextCursor::KeepAnchor);
            cursor.insertText(insert, format);
            QJsonArray adjusted;
            for (const auto &value : outlines) {
                auto outline = value.toObject();
                int a = outline.value("start").toInt(), b = outline.value("end").toInt();
                const int delta = static_cast<int>(insert.size()) - (end - start);
                const bool inherits = a <= start && b > start;
                a = a >= end ? a + delta : (a > start ? start + static_cast<int>(insert.size()) : a);
                b = b >= end ? b + delta : (b > start ? start + (inherits ? static_cast<int>(insert.size()) : 0) : b);
                if (b > a) { outline.insert("start", a); outline.insert("end", b); adjusted.append(outline); }
            }
            outlines = adjusted;
        }
        ++count;
    }
    result.insert("text", rich ? doc.toPlainText() : changed);
    result.insert("count", count);
    result.insert("selection_outlines", outlines);
    if (rich) result.insert("html", doc.toHtml());
    return result;
}

extern "C" __declspec(dllexport) int moxzk_qt_search(
    const char *input, size_t inputLength, char *output, size_t capacity, size_t *length) noexcept {
    if (!input || !output || !length || inputLength > 8 * 1024 * 1024 || capacity < 2) return 2;
    *length = 0;
    auto report = [&](const QByteArray &bytes) {
        *length = bytes.size();
        if (static_cast<size_t>(bytes.size()) > capacity) return false;
        std::memcpy(output, bytes.constData(), bytes.size());
        return true;
    };
    try {
        (void)application();
        QJsonParseError error;
        const auto parsed = QJsonDocument::fromJson(QByteArray(input, inputLength), &error);
        if (error.error != QJsonParseError::NoError || !parsed.isObject()) throw std::runtime_error("invalid search JSON");
        const auto bytes = QJsonDocument(searchEvaluate(parsed.object())).toJson(QJsonDocument::Compact);
        if (bytes.size() > 16 * 1024 * 1024) throw std::runtime_error("search output exceeds 16 MiB");
        return report(bytes) ? 0 : 3;
    } catch (const std::exception &error) { report(error.what()); return 1; }
    catch (...) { report("unknown search exception"); return 1; }
}
