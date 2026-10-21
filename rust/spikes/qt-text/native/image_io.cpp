// Bounded raster codecs; Rust owns publication and ZIP files.
extern "C" __declspec(dllexport) int moxzk_qt_encode(
    const unsigned char *rgba, size_t rgbaLength, unsigned width, unsigned height,
    const char *format, size_t formatLength, unsigned char *output, size_t outputCapacity,
    size_t *outputLength, char *error, size_t errorCapacity) noexcept {
    if (!rgba || !format || !output || !outputLength || !error || errorCapacity < 2 ||
        width < 1 || height < 1 || width > 16384 || height > 16384 ||
        static_cast<size_t>(width) * height > 64000000 || rgbaLength != static_cast<size_t>(width) * height * 4 ||
        formatLength > 8 || outputCapacity > 512 * 1024 * 1024) return 2;
    *outputLength = 0;
    auto report = [&](const char *message) { const size_t n = std::min(std::strlen(message), errorCapacity - 1); std::memcpy(error, message, n); error[n] = 0; };
    try {
        // Owned QImage/QBuffer/QImageWriter operations are reentrant after GUI initialization.
        if (!qobject_cast<QGuiApplication *>(QCoreApplication::instance())) (void)application();
        const QByteArray codec(format, formatLength);
        if (codec != "png" && codec != "jpeg" && codec != "webp") throw std::runtime_error("unsupported retained image encoder");
        if (!QImageWriter::supportedImageFormats().contains(codec)) throw std::runtime_error("requested native encoder plugin is not staged");
        const QImage image(rgba, width, height, width * 4, QImage::Format_RGBA8888);
        const auto rgb = image.convertToFormat(QImage::Format_RGB888);
        if (rgb.isNull()) throw std::runtime_error("encoder RGB allocation failed");
        QByteArray bytes;
        QBuffer buffer(&bytes);
        if (!buffer.open(QIODevice::WriteOnly)) throw std::runtime_error("encoder buffer failed");
        QImageWriter writer(&buffer, codec);
        if (codec == "jpeg") writer.setQuality(75);
        else if (codec == "webp") writer.setQuality(80);
        if (!writer.write(rgb)) throw std::runtime_error(writer.errorString().toStdString());
        if (static_cast<size_t>(bytes.size()) > outputCapacity) { report("encoded output exceeds caller buffer"); return 3; }
        std::memcpy(output, bytes.constData(), bytes.size());
        *outputLength = bytes.size();
        return 0;
    } catch (const std::exception &exception) { report(exception.what()); return 1; }
    catch (...) { report("unknown encoder failure"); return 1; }
}

extern "C" __declspec(dllexport) int moxzk_qt_decode_jpeg(
    const unsigned char *encoded, size_t encodedLength, unsigned char *rgba, size_t rgbaLength,
    unsigned *width, unsigned *height, char *error, size_t errorCapacity) noexcept {
    if (!encoded || !width || !height || !error || errorCapacity < 2 || encodedLength > 256 * 1024 * 1024) return 2;
    auto report = [&](const char *message) { const size_t n = std::min(std::strlen(message), errorCapacity - 1); std::memcpy(error, message, n); error[n] = 0; };
    try {
        (void)application();
        QByteArray bytes = QByteArray::fromRawData(reinterpret_cast<const char *>(encoded), encodedLength);
        QBuffer buffer(&bytes);
        if (!buffer.open(QIODevice::ReadOnly)) throw std::runtime_error("JPEG buffer failed");
        QImageReader reader(&buffer, "jpeg");
        reader.setAutoTransform(false);
        const QSize size = reader.size();
        if (!size.isValid() || size.width() > 16384 || size.height() > 16384 ||
            static_cast<size_t>(size.width()) * size.height() > 64000000)
            throw std::runtime_error("invalid or excessive JPEG dimensions, or missing plugin");
        *width = size.width(); *height = size.height();
        if (!rgba) return 0;
        if (rgbaLength != static_cast<size_t>(*width) * *height * 4) return 2;
        const auto image = reader.read().convertToFormat(QImage::Format_RGBA8888);
        if (image.isNull()) throw std::runtime_error(reader.errorString().toStdString());
        std::memcpy(rgba, image.constBits(), rgbaLength);
        return 0;
    } catch (const std::exception &exception) { report(exception.what()); return 1; }
    catch (...) { report("unknown JPEG decoder failure"); return 1; }
}

// QImage painting is safe on a worker after the GUI application has initialized.
extern "C" __declspec(dllexport) int moxzk_qt_translation_labels(
    unsigned char *rgba, size_t rgbaLength, unsigned width, unsigned height,
    const char *json, size_t jsonLength, char *error, size_t errorCapacity) noexcept {
    if (!rgba || !json || !error || errorCapacity < 2 || width < 1 || height < 1 ||
        width > 16384 || height > 16384 || static_cast<size_t>(width) * height > 64000000 ||
        rgbaLength != static_cast<size_t>(width) * height * 4 || jsonLength > 1024 * 1024) return 2;
    auto report = [&](const char *message) { const size_t n = std::min(std::strlen(message), errorCapacity - 1); std::memcpy(error, message, n); error[n] = 0; };
    try {
        if (!qobject_cast<QGuiApplication *>(QCoreApplication::instance()))
            throw std::runtime_error("translation labels require the initialized GUI application");
        QJsonParseError parse;
        const auto doc = QJsonDocument::fromJson(QByteArray(json, jsonLength), &parse);
        if (parse.error != QJsonParseError::NoError || !doc.isArray() || doc.array().size() > 180)
            throw std::runtime_error("invalid translation labels");
        QImage image(rgba, width, height, width * 4, QImage::Format_RGBA8888);
        QPainter painter(&image);
        if (!painter.isActive()) throw std::runtime_error("translation label painter failed");
        QFont font(QStringLiteral("Tahoma"));
        font.setPixelSize(18);
        painter.setFont(font);
        painter.setPen(Qt::black);
        painter.setRenderHint(QPainter::TextAntialiasing, true);
        for (const auto &value : doc.array()) {
            const auto label = value.toObject();
            const auto text = label.value("text").toString();
            const int x = label.value("x").toInt(-1), y = label.value("y").toInt(-1);
            if (text.isEmpty() || text.size() > 128 || x < 0 || y < 0 ||
                x + 300 > static_cast<int>(width) || y + 24 > static_cast<int>(height))
                throw std::runtime_error("invalid translation label placement");
            painter.drawText(QRect(x, y, 300, 24), Qt::AlignLeft | Qt::AlignTop | Qt::TextSingleLine, text);
        }
        return 0;
    } catch (const std::exception &exception) { report(exception.what()); return 1; }
    catch (...) { report("unknown translation label failure"); return 1; }
}
