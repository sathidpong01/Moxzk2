#include "settings.hpp"
#include "credentials.hpp"

#include <QCheckBox>
#include <QComboBox>
#include <QCryptographicHash>
#include <QDoubleSpinBox>
#include <QFileInfo>
#include <QFormLayout>
#include <QGroupBox>
#include <QHBoxLayout>
#include <QJsonArray>
#include <QLabel>
#include <QLineEdit>
#include <QLocale>
#include <QPlainTextEdit>
#include <QPushButton>
#include <QSignalBlocker>
#include <QSettings>
#include <QSpinBox>
#include <QStringList>
#include <QTemporaryDir>
#include <QVBoxLayout>
#include <QWidget>

#include <stdexcept>

namespace {
void check(bool value) {
    if (!value) throw std::runtime_error("Translation settings self-test failed");
}
}

TranslationSettings::TranslationSettings(const QString& iniPath, QObject* parent)
    : QObject(parent), isolated_(!iniPath.isEmpty()) {
    // Select the store and credential namespace before reading either one.
    store_ = isolated_ ? new QSettings(iniPath, QSettings::IniFormat, this)
                       : new QSettings("Moxzk", "Moxzk", this);
    if (isolated_) store_->setFallbacksEnabled(false);
    credentialService_ = isolated_
        ? QStringLiteral("Moxzk.NativeTest.") + QString::fromLatin1(QCryptographicHash::hash(
            QFileInfo(iniPath).absoluteFilePath().toUtf8(), QCryptographicHash::Sha256).toHex())
        : QStringLiteral("Moxzk.Ollama");

    const auto checkbox = [this](const char* name, const char* key, const QString& text, bool fallback) {
        auto* control = new QCheckBox(text);
        control->setObjectName(name);
        control->setChecked(store_->value(key, fallback).toBool());
        return control;
    };
    const auto spin = [this](const char* name, const char* key, int minimum, int maximum, int fallback) {
        auto* control = new QSpinBox;
        control->setObjectName(name);
        control->setLocale(QLocale(QLocale::English));
        control->setRange(minimum, maximum);
        control->setValue(store_->value(key, fallback).toInt());
        return control;
    };
    const auto line = [this](const char* name, const char* key, const QString& fallback = QString()) {
        auto* control = new QLineEdit(store_->value(key, fallback).toString());
        control->setObjectName(name);
        return control;
    };

    // General page
    generalPage = new QWidget;
    generalPage->setObjectName("generalSettingsPage");
    auto* generalLayout = new QVBoxLayout(generalPage);
    auto* generalForm = new QFormLayout;
    languageCombo = new QComboBox;
    languageCombo->setObjectName("languageCombo");
    languageCombo->addItem("English");
    languageCombo->addItem(QString::fromUtf8("ภาษาไทย"));
    const QString savedLang = store_->value("language", "English").toString();
    int langIdx = languageCombo->findText(savedLang);
    languageCombo->setCurrentIndex(langIdx >= 0 ? langIdx : 0);
    themeCombo = new QComboBox;
    themeCombo->setObjectName("themeCombo");
    themeCombo->addItem("Dark");
    themeCombo->addItem("Light");
    const QString savedTheme = store_->value("theme", "Dark").toString();
    int themeIdx = themeCombo->findText(savedTheme);
    themeCombo->setCurrentIndex(themeIdx >= 0 ? themeIdx : 0);
    generalForm->addRow(tr("Language / ภาษา"), languageCombo);
    generalForm->addRow(tr("Theme / ธีม"), themeCombo);
    generalLayout->addLayout(generalForm);
    generalLayout->addStretch();

    // Tools extra controls
    detectorCombo = new QComboBox;
    detectorCombo->setObjectName("detectorCombo");
    detectorCombo->addItem("RT-DETR-v2");
    const QString savedDetector = store_->value("tools/detector", "RT-DETR-v2").toString();
    int detIdx = detectorCombo->findText(savedDetector);
    detectorCombo->setCurrentIndex(detIdx >= 0 ? detIdx : 0);
    useGpuCheck = checkbox("useGpuCheck", "tools/use_gpu", tr("Use GPU Acceleration / ใช้ GPU"), true);
    hdStrategyCombo = new QComboBox;
    hdStrategyCombo->setObjectName("hdStrategyCombo");
    hdStrategyCombo->addItem("Resize");
    hdStrategyCombo->addItem("Original");
    hdStrategyCombo->addItem("Crop");
    const QString savedStrategy = store_->value("tools/hd_strategy/strategy", "Resize").toString();
    int stratIdx = hdStrategyCombo->findText(savedStrategy);
    hdStrategyCombo->setCurrentIndex(stratIdx >= 0 ? stratIdx : 0);
    resizeLimitSpin = spin("resizeLimitSpin", "tools/hd_strategy/resize_limit", 100, 3000, 960);
    cropMarginSpin = spin("cropMarginSpin", "tools/hd_strategy/crop_margin", 0, 3000, 512);
    cropTriggerSpin = spin("cropTriggerSpin", "tools/hd_strategy/crop_trigger_size", 0, 3000, 512);
    auto syncHdStrategy = [this]() {
        const QString s = hdStrategyCombo->currentText();
        resizeLimitSpin->setEnabled(s == "Resize");
        cropMarginSpin->setEnabled(s == "Crop");
        cropTriggerSpin->setEnabled(s == "Crop");
    };
    connect(hdStrategyCombo, &QComboBox::currentTextChanged, this, syncHdStrategy);
    syncHdStrategy();

    // Save & Export Policy
    saveExportPage = new QWidget;
    saveExportPage->setObjectName("saveExportSettingsPage");
    auto* seLayout = new QVBoxLayout(saveExportPage);
    auto* asGroup = new QGroupBox(tr("Auto-Save / การบันทึกอัตโนมัติ"));
    auto* asForm = new QFormLayout(asGroup);
    projectAutosaveEnabled = checkbox("projectAutosaveEnabled", "export/project_autosave_enabled", tr("Enable Project Auto-Save / บันทึกโปรเจกต์อัตโนมัติ"), false);
    projectAutosaveInterval = spin("projectAutosaveInterval", "export/project_autosave_interval_min", 1, 120, 3);
    projectAutosaveFolder = line("projectAutosaveFolder", "export/project_autosave_folder", "");
    asForm->addRow(projectAutosaveEnabled);
    asForm->addRow(tr("Interval (minutes) / ทุกๆ (นาที)"), projectAutosaveInterval);
    asForm->addRow(tr("Auto-save folder / โฟลเดอร์สำรอง"), projectAutosaveFolder);
    seLayout->addWidget(asGroup);
    auto* expGroup = new QGroupBox(tr("Automatic Export / การส่งออกอัตโนมัติ"));
    auto* expLayout = new QVBoxLayout(expGroup);
    exportRawText = checkbox("exportRawText", "export/export_raw_text", tr("Export Raw Text / ส่งออกข้อความดิบ"), false);
    exportTranslatedText = checkbox("exportTranslatedText", "export/export_translated_text", tr("Export Translated Text / ส่งออกข้อความแปล"), false);
    exportInpaintedImage = checkbox("exportInpaintedImage", "export/export_inpainted_image", tr("Export Inpainted Image / ส่งออกภาพลบต้นฉบับ"), false);
    expLayout->addWidget(exportRawText);
    expLayout->addWidget(exportTranslatedText);
    expLayout->addWidget(exportInpaintedImage);
    seLayout->addWidget(expGroup);
    seLayout->addStretch();

    // Shortcuts
    shortcutsPage = new QWidget;
    shortcutsPage->setObjectName("shortcutsSettingsPage");
    auto* scLayout = new QVBoxLayout(shortcutsPage);
    auto* scGroup = new QGroupBox(tr("Shortcuts / คีย์ลัด"));
    auto* scForm = new QFormLayout(scGroup);
    shortcutSaveProject = line("shortcut_save_project", "shortcuts/save_project", "Ctrl+S");
    shortcutSaveCurrentImage = line("shortcut_save_current_image", "shortcuts/save_current_image", "Ctrl+E");
    shortcutUndo = line("shortcut_undo", "shortcuts/undo", "Ctrl+Z");
    shortcutRedo = line("shortcut_redo", "shortcuts/redo", "Ctrl+Y");
    shortcutDeleteSelectedBox = line("shortcut_delete_selected_box", "shortcuts/delete_selected_box", "Delete");
    shortcutRestoreTextBlocks = line("shortcut_restore_text_blocks", "shortcuts/restore_text_blocks", "Ctrl+Shift+R");
    shortcutToggleBrushStrokes = line("shortcut_toggle_brush_strokes", "shortcuts/toggle_brush_strokes", "Ctrl+D");
    scForm->addRow(tr("Save Project / บันทึกโปรเจกต์"), shortcutSaveProject);
    scForm->addRow(tr("Save Current Image / บันทึกภาพ"), shortcutSaveCurrentImage);
    scForm->addRow(tr("Undo / ย้อนกลับ"), shortcutUndo);
    scForm->addRow(tr("Redo / ทำซ้ำ"), shortcutRedo);
    scForm->addRow(tr("Delete Box / ลบกล่อง"), shortcutDeleteSelectedBox);
    scForm->addRow(tr("Restore Text Blocks / คืนค่าบล็อก"), shortcutRestoreTextBlocks);
    scForm->addRow(tr("Toggle Brush / เปิดปิดแปรง"), shortcutToggleBrushStrokes);
    scLayout->addWidget(scGroup);
    shortcutsReset = new QPushButton(tr("Reset to Defaults / คืนค่าเริ่มต้น"));
    shortcutsReset->setObjectName("shortcutsReset");
    connect(shortcutsReset, &QPushButton::clicked, this, [this] {
        shortcutSaveProject->setText("Ctrl+S");
        shortcutSaveCurrentImage->setText("Ctrl+E");
        shortcutUndo->setText("Ctrl+Z");
        shortcutRedo->setText("Ctrl+Y");
        shortcutDeleteSelectedBox->setText("Delete");
        shortcutRestoreTextBlocks->setText("Ctrl+Shift+R");
        shortcutToggleBrushStrokes->setText("Ctrl+D");
    });
    scLayout->addWidget(shortcutsReset);
    scLayout->addStretch();

    provider = new QComboBox;
    provider->setObjectName("settingsProvider");
    for (const QString& id : {QStringLiteral("Ollama"), QStringLiteral("Custom"),
         QStringLiteral("Gemini-3.8-Flash"), QStringLiteral("Gemini-3.5-Flash-Lite"),
         QStringLiteral("Gemini-3.1-Flash-Lite")}) provider->addItem(id, id);
    const QString savedProvider = store_->value("tools/translator", "Ollama").toString();
    int providerIndex = provider->findData(savedProvider);
    // Retain every Gemini alias accepted by the Rust provider without upgrading the model.
    const QStringList aliases{"Gemini-2.5-Flash-Lite", "Gemini-2.5-Pro", "gemini-2.5-flash-lite",
        "gemini-2.5-pro", "gemini-3.1-flash-lite", "gemini-3.5-flash-lite", "gemini-3.8-flash"};
    if (providerIndex < 0 && aliases.contains(savedProvider)) {
        provider->addItem(savedProvider, savedProvider);
        providerIndex = provider->count() - 1;
    }
    provider->setCurrentIndex(qMax(0, providerIndex));

    llmPage = new QWidget;
    auto* layout = new QVBoxLayout(llmPage);
    layout->addWidget(new QLabel(tr("General translation preferences (all stories):")));
    generalRules = new QPlainTextEdit;
    generalRules->setObjectName("generalRules");
    generalRules->setPlaceholderText(tr("Optional preferences shared by all stories, e.g. concise natural Thai."));
    generalRules->setPlainText(store_->value("llm/general_translation_rules", "").toString());
    layout->addWidget(generalRules);
    imageInput = new QCheckBox(tr("Provide Image as Input to AI"));
    imageInput->setObjectName("imageInput");
    imageInput->setChecked(store_->value("llm/image_input_enabled", false).toBool());
    layout->addWidget(imageInput);
    auto* continuity = new QGroupBox(tr("Story Continuity"));
    auto* contextForm = new QFormLayout(continuity);
    continuityEnabled = checkbox("continuityEnabled", "llm/continuity_enabled", tr("Use context from nearby pages"), true);
    previousPages = spin("previousPages", "llm/previous_context_pages", 0, 10, 3);
    nextPages = spin("nextPages", "llm/next_preview_pages", 0, 2, 1);
    skipEmpty = checkbox("skipEmpty", "llm/skip_empty_context_pages", tr("Skip pages with no text"), true);
    skipSfx = checkbox("skipSfx", "llm/skip_sfx_only_context_pages", tr("Skip likely sound-effect-only pages"), true);
    contextForm->addRow(continuityEnabled);
    contextForm->addRow(tr("Previous meaningful pages"), previousPages);
    contextForm->addRow(tr("Next-page previews"), nextPages);
    contextForm->addRow(skipEmpty);
    contextForm->addRow(skipSfx);
    auto syncContinuity = [this](bool enabled) {
        previousPages->setEnabled(enabled); nextPages->setEnabled(enabled);
        skipEmpty->setEnabled(enabled); skipSfx->setEnabled(enabled);
    };
    connect(continuityEnabled, &QCheckBox::toggled, this, syncContinuity);
    syncContinuity(continuityEnabled->isChecked());
    layout->addWidget(continuity);

    auto* ollama = new QGroupBox(tr("Ollama"));
    auto* form = new QFormLayout(ollama);
    form->setRowWrapPolicy(QFormLayout::WrapLongRows);
    ollamaMode = new QComboBox;
    ollamaMode->setObjectName("ollamaMode");
    ollamaMode->addItem(tr("This computer"), "local");
    ollamaMode->addItem(tr("Direct Ollama Cloud"), "cloud");
    ollamaMode->addItem(tr("Remote Ollama"), "remote");
    ollamaMode->setCurrentIndex(qMax(0, ollamaMode->findData(store_->value("llm/ollama/mode", "local"))));
    ollamaHost = line("ollamaHost", "llm/ollama/host", "http://localhost:11434");
    ollamaKey = new QLineEdit;
    ollamaKey->setObjectName("ollamaKey");
    ollamaKey->setEchoMode(QLineEdit::Password);
    try { ollamaKey->setText(moxzk::credentials::read(credentialService_)); }
    catch (...) { loadWarning = tr("Could not read saved Ollama credentials. Enter a key to continue."); }
    ollamaModel = new QComboBox;
    ollamaModel->setObjectName("ollamaModel");
    ollamaModel->setEditable(true);
    ollamaModel->setCurrentText(store_->value("llm/ollama/model", "").toString());
    ollamaTemperature = new QDoubleSpinBox;
    ollamaTemperature->setObjectName("temperature");
    ollamaTemperature->setLocale(QLocale(QLocale::English));
    ollamaTemperature->setRange(0, 2);
    ollamaTemperature->setSingleStep(0.1);
    ollamaTemperature->setValue(store_->value("llm/ollama/temperature", 0.2).toDouble());
    ollamaContext = spin("numCtx", "llm/ollama/num_ctx", 512, 1048576, 8192);
    ollamaMaxTokens = spin("numPredict", "llm/ollama/num_predict", 128, 1048576, 5000);
    ollamaTimeout = spin("ollamaTimeout", "llm/ollama/timeout", 10, 3600, 300);
    form->addRow(tr("Connection"), ollamaMode);
    form->addRow(tr("Host"), ollamaHost);
    form->addRow(tr("API Key"), ollamaKey);
    auto* modelRow = new QHBoxLayout;
    ollamaRefresh = new QPushButton(tr("Refresh Models"));
    ollamaRefresh->setObjectName("ollamaRefresh");
    ollamaPull = new QPushButton(tr("Pull Model"));
    ollamaPull->setObjectName("ollamaPull");
    ollamaCancel = new QPushButton(tr("Cancel"));
    ollamaCancel->setObjectName("ollamaCancel");
    modelRow->addWidget(ollamaModel, 1);
    modelRow->addWidget(ollamaRefresh);
    modelRow->addWidget(ollamaPull);
    modelRow->addWidget(ollamaCancel);
    form->addRow(tr("Model"), modelRow);
    ollamaStatus = new QLabel(tr("Local Ollama uses your signed-in Ollama account for cloud models automatically."));
    ollamaStatus->setObjectName("ollamaStatus");
    ollamaStatus->setWordWrap(true);
    ollamaStatus->setTextFormat(Qt::PlainText);
    form->addRow(ollamaStatus);
    form->addRow(tr("Temperature"), ollamaTemperature);
    form->addRow(tr("Context Length"), ollamaContext);
    form->addRow(tr("Maximum Output Tokens"), ollamaMaxTokens);
    form->addRow(tr("Timeout (seconds)"), ollamaTimeout);
    auto syncMode = [this, form] {
        const QString mode = ollamaMode->currentData().toString();
        ollamaHost->setReadOnly(mode != "remote");
        const auto current=ollamaHost->text().trimmed();
        if (mode == "local" && (current.isEmpty() || current == "https://ollama.com"))
            ollamaHost->setText("http://localhost:11434");
        if (mode == "cloud" && (current.isEmpty() || current == "http://localhost:11434"))
            ollamaHost->setText("https://ollama.com");
        form->setRowVisible(ollamaKey, mode != "local");
        syncCloudSuggestions();
        syncModelControls();
        syncModelToolbar();
    };
    connect(ollamaMode, &QComboBox::currentIndexChanged, this, syncMode);
    syncMode();
    layout->addWidget(ollama);
    layout->addStretch();

    credentialsPage = new QWidget;
    auto* credentialForm = new QFormLayout(credentialsPage);
    auto* info = new QLabel(tr("Ollama connection settings are on the LLMs page. Save Keys stores Ollama in Windows Credential Manager and Gemini/Custom in application settings."));
    info->setWordWrap(true);
    credentialForm->addRow(info);
    saveKeys = checkbox("saveKeys", "credentials/save_keys", tr("Save Keys"), false);
    credentialForm->addRow(saveKeys);
    const auto credentialLine = [&](const char* name, const char* key, bool secret) {
        auto* control = new QLineEdit;
        control->setObjectName(name);
        if (saveKeys->isChecked()) control->setText(store_->value(key, "").toString());
        if (secret) control->setEchoMode(QLineEdit::Password);
        return control;
    };
    geminiKey = credentialLine("geminiKey", "credentials/Google Gemini_api_key", true);
    customKey = credentialLine("customKey", "credentials/Custom_api_key", true);
    customUrl = credentialLine("customUrl", "credentials/Custom_api_url", false);
    customModel = credentialLine("customModel", "credentials/Custom_model", false);
    credentialForm->addRow(tr("Google Gemini API Key"), geminiKey);
    credentialForm->addRow(tr("Custom API Key"), customKey);
    credentialForm->addRow(tr("Custom API URL"), customUrl);
    credentialForm->addRow(tr("Custom Model"), customModel);
    connect(ollamaRefresh, &QPushButton::clicked, this, [this] { requestModels("models_refresh"); });
    connect(ollamaPull, &QPushButton::clicked, this, [this] { requestModels("models_pull"); });
    connect(ollamaCancel, &QPushButton::clicked, this, &TranslationSettings::cancelModels);
    const auto changed = [this] { cancelModels(); syncModelControls(); syncModelToolbar(); };
    connect(provider, &QComboBox::currentIndexChanged, this, changed);
    connect(ollamaMode, &QComboBox::currentIndexChanged, this, changed);
    connect(ollamaHost, &QLineEdit::textChanged, this, changed);
    connect(ollamaKey, &QLineEdit::textChanged, this, changed);
    connect(ollamaModel, &QComboBox::currentTextChanged, this, changed);
    const auto invalidateCapabilities = [this] { imageInput->setEnabled(true); };
    connect(provider, &QComboBox::currentIndexChanged, this, invalidateCapabilities);
    connect(ollamaMode, &QComboBox::currentIndexChanged, this, invalidateCapabilities);
    connect(ollamaHost, &QLineEdit::textChanged, this, invalidateCapabilities);
    connect(ollamaModel, &QComboBox::currentTextChanged, this, invalidateCapabilities);
    connect(ollamaTimeout, &QSpinBox::valueChanged, this, changed);
    connect(customModel, &QLineEdit::textChanged, this, [this] { syncModelToolbar(); });
    connect(provider, &QObject::destroyed, this, [this] { provider = nullptr; });
    connect(llmPage, &QObject::destroyed, this, [this] { llmPage = nullptr; });
    connect(credentialsPage, &QObject::destroyed, this, [this] { credentialsPage = nullptr; });
    connect(generalPage, &QObject::destroyed, this, [this] { generalPage = nullptr; });
    connect(saveExportPage, &QObject::destroyed, this, [this] { saveExportPage = nullptr; });
    connect(shortcutsPage, &QObject::destroyed, this, [this] { shortcutsPage = nullptr; });
    connect(detectorCombo, &QObject::destroyed, this, [this] { detectorCombo = nullptr; });
    connect(useGpuCheck, &QObject::destroyed, this, [this] { useGpuCheck = nullptr; });
    connect(hdStrategyCombo, &QObject::destroyed, this, [this] { hdStrategyCombo = nullptr; });
    connect(resizeLimitSpin, &QObject::destroyed, this, [this] { resizeLimitSpin = nullptr; });
    connect(cropMarginSpin, &QObject::destroyed, this, [this] { cropMarginSpin = nullptr; });
    connect(cropTriggerSpin, &QObject::destroyed, this, [this] { cropTriggerSpin = nullptr; });
    if (store_->status() != QSettings::NoError)
        throw std::runtime_error("Could not load translation settings");
}

TranslationSettings::~TranslationSettings() {
    // The settings dialog owns attached widgets; standalone test instances own the rest.
    if (provider && !provider->parentWidget()) delete provider;
    if (llmPage && !llmPage->parentWidget()) delete llmPage;
    if (credentialsPage && !credentialsPage->parentWidget()) delete credentialsPage;
    if (generalPage && !generalPage->parentWidget()) delete generalPage;
    if (saveExportPage && !saveExportPage->parentWidget()) delete saveExportPage;
    if (shortcutsPage && !shortcutsPage->parentWidget()) delete shortcutsPage;
    if (detectorCombo && !detectorCombo->parentWidget()) delete detectorCombo;
    if (useGpuCheck && !useGpuCheck->parentWidget()) delete useGpuCheck;
    if (hdStrategyCombo && !hdStrategyCombo->parentWidget()) delete hdStrategyCombo;
    if (resizeLimitSpin && !resizeLimitSpin->parentWidget()) delete resizeLimitSpin;
    if (cropMarginSpin && !cropMarginSpin->parentWidget()) delete cropMarginSpin;
    if (cropTriggerSpin && !cropTriggerSpin->parentWidget()) delete cropTriggerSpin;
}

QJsonObject TranslationSettings::config() const {
    const QString id = provider->currentData().toString();
    if (id == "Custom") return {{"provider", "Custom"}, {"config", QJsonObject{
        {"api_url", customUrl->text().trimmed()}, {"model", customModel->text().trimmed()},
        {"api_key", customKey->text().trimmed()}, {"timeout_seconds", 120}}}};
    if (id != "Ollama") return {{"provider", "Gemini"}, {"config", QJsonObject{
        {"model", id}, {"api_key", geminiKey->text().trimmed()}, {"timeout_seconds", 30}}}};
    return {{"provider", "Ollama"}, {"config", ollamaConfig()}};
}

QJsonObject TranslationSettings::ollamaConfig() const {
    const QString mode = ollamaMode->currentData().toString();
    QString key;
    if (mode != "local") {
        key = ollamaKey->text().trimmed();
        if (key.isEmpty()) {
            try { key = moxzk::credentials::read(credentialService_).trimmed(); } catch (...) {}
        }
        if (key.isEmpty() && !isolated_) key = qEnvironmentVariable("OLLAMA_API_KEY").trimmed();
    }
    const QString host = mode == "local" ? "http://localhost:11434"
        : mode == "cloud" ? "https://ollama.com" : ollamaHost->text().trimmed();
    return {{"mode", mode}, {"host", host},
        {"model", ollamaModel->currentText().trimmed()}, {"api_key", key},
        {"timeout_seconds", ollamaTimeout->value()}};
}

void TranslationSettings::syncModelControls() {
    ollamaRefresh->setEnabled(!modelsBusy_);
    ollamaPull->setVisible(ollamaMode->currentData() != "cloud");
    ollamaPull->setEnabled(!modelsBusy_);
    ollamaCancel->setEnabled(modelsBusy_ && !modelsCancelling_);
}

void TranslationSettings::syncCloudSuggestions() {
    const QSignalBlocker blocker(ollamaModel);
    const QString selected = ollamaModel->currentText();
    for (int i = ollamaModel->count() - 1; i >= 0; --i)
        if (ollamaModel->itemData(i).toJsonObject().value("free_cloud_suggestion").toBool())
            ollamaModel->removeItem(i);
    if (ollamaMode->currentData() == "cloud") {
        for (const QString& name : {QStringLiteral("gemma4:31b"), QStringLiteral("gpt-oss:120b"),
                QStringLiteral("gpt-oss:20b"), QStringLiteral("nemotron-3-nano:30b"),
                QStringLiteral("nemotron-3-super"), QStringLiteral("nemotron-3-ultra")})
            if (ollamaModel->findText(name) < 0)
                ollamaModel->addItem(name, QJsonObject{{"free_cloud_suggestion", true}});
    }
    if (!selected.isEmpty()) ollamaModel->setCurrentText(selected);
}

void TranslationSettings::bindModelToolbar(QComboBox* combo) {
    if (modelToolbar_) disconnect(modelToolbar_, nullptr, this, nullptr);
    modelToolbar_ = combo;
    if (!combo) return;
    combo->setFocusPolicy(Qt::NoFocus);
    combo->setToolTip(tr("Model used for the next translation"));
    connect(combo, &QComboBox::currentTextChanged, this, [this](const QString& model) {
        if (provider->currentData() != "Ollama") return;
        // Do not rebuild the active editor while its user is typing or composing text.
        const QSignalBlocker blocker(ollamaModel);
        ollamaModel->setCurrentText(model);
        imageInput->setEnabled(true);
        cancelModels();
        syncModelControls();
        if (!model.trimmed().isEmpty()) {
            store_->setValue("llm/ollama/model", model.trimmed());
            store_->sync();
            if (store_->status() != QSettings::NoError)
                ollamaStatus->setText(tr("Could not save the selected Ollama model."));
        }
    });
    syncModelToolbar();
}

void TranslationSettings::syncModelToolbar() {
    if (!modelToolbar_) return;
    const QSignalBlocker blocker(modelToolbar_);
    const QString id = provider->currentData().toString();
    const bool ollama = id == "Ollama";
    modelToolbar_->setEditable(ollama);
    modelToolbar_->clear();
    QString selected = ollamaModel->currentText();
    if (ollama) {
        for (int i = 0; i < ollamaModel->count(); ++i)
            modelToolbar_->addItem(ollamaModel->itemText(i), ollamaModel->itemData(i));
        if (!selected.isEmpty() && modelToolbar_->findText(selected) < 0)
            modelToolbar_->addItem(selected);
    } else {
        selected = id == "Custom" && !customModel->text().trimmed().isEmpty()
            ? customModel->text().trimmed() : id;
        modelToolbar_->addItem(selected);
    }
    modelToolbar_->setCurrentText(selected);
    modelToolbar_->setEnabled(ollama && modelToolbar_->count() > 0);
}

void TranslationSettings::requestModels(const QString& action) {
    if (modelsBusy_ || !modelAction) return;
    if (action == "models_pull" && ollamaMode->currentData() == "cloud") return;
    if (action == "models_pull" && ollamaModel->currentText().trimmed().isEmpty()) {
        ollamaStatus->setText(tr("Enter a model name to pull."));
        return;
    }
    // JSON numbers must remain exact across the native/Rust boundary.
    if (modelRequestId_ >= 9007199254740990ULL) {
        ollamaStatus->setText(tr("Restart the application to request models again."));
        return;
    }
    ++modelRequestId_;
    modelsBusy_ = true;
    modelsCancelling_ = false;
    ollamaStatus->setText(action == "models_pull" ? tr("Pulling model…") : tr("Connecting to Ollama…"));
    syncModelControls();
    modelAction({{"action", action}, {"request_id", static_cast<double>(modelRequestId_)},
        {"config", ollamaConfig()}});
}

void TranslationSettings::cancelModels() {
    if (!modelsBusy_ || modelsCancelling_) return;
    // Reserve the final exact ID for cancellation when starting the preceding request.
    if (modelRequestId_ < 9007199254740991ULL) ++modelRequestId_;
    modelsCancelling_ = true;
    ollamaStatus->setText(tr("Cancelling…"));
    syncModelControls();
    if (modelAction) modelAction({{"action", "models_cancel"},
        {"request_id", static_cast<double>(modelRequestId_)}, {"config", ollamaConfig()}});
}

void TranslationSettings::updateModels(const QJsonObject& status) {
    if (modelRequestId_ == 0 || status.value("request_id").toDouble(-1) != static_cast<double>(modelRequestId_)) return;
    const QString state = status.value("status").toString();
    if (!modelsBusy_) return;
    modelsBusy_ = status.value("busy").toBool();
    modelsCancelling_ = modelsBusy_ && state == "cancelling";
    if ((state == "ready" || state == "pulled") && status.value("models").isArray()) {
        const QString selected = ollamaModel->currentText();
        const QSignalBlocker blocker(ollamaModel);
        ollamaModel->clear();
        for (const auto& value : status.value("models").toArray()) {
            const QJsonObject model = value.toObject();
            const QString name = model.value("name").toString();
            if (!name.isEmpty()) ollamaModel->addItem(name, model);
        }
        syncCloudSuggestions();
        if (!selected.isEmpty()) ollamaModel->setCurrentText(selected);
        syncModelToolbar();
    }
    if (state == "ready" && provider->currentData() == "Ollama"
        && status.value("capabilities").isArray()) {
        const bool vision = status.value("capabilities").toArray().contains(QJsonValue("vision"));
        imageInput->setEnabled(vision);
        if (!vision) imageInput->setChecked(false);
    }
    QString message = status.value("message").toString();
    if (message.isEmpty()) {
        if (state == "ready") {
            QStringList capabilities;
            for (const auto& value : status.value("capabilities").toArray()) capabilities.append(value.toString());
            message = tr("Connected. %1 model(s) available. Selected model: %2.")
                .arg(status.value("models").toArray().size())
                .arg(capabilities.isEmpty() ? tr("unknown capabilities") : capabilities.join(", "));
        } else if (state == "cancelled") message = tr("Cancelled.");
        else if (state == "pulled") message = tr("Model pull completed.");
        else if (state == "failed") message = tr("Ollama model request failed.");
    }
    const double total = status.value("total").toDouble();
    if (total > 0 && state == "pulling")
        message += tr(" (%1%)").arg(qBound(0, static_cast<int>(status.value("completed").toDouble() / total * 100), 100));
    if (!message.isEmpty()) ollamaStatus->setText(message);
    syncModelControls();
}

QJsonObject TranslationSettings::options() const {
    const bool ollama=provider->currentData() == "Ollama";
    const int modelIndex = ollamaModel->findText(ollamaModel->currentText(), Qt::MatchExactly | Qt::MatchCaseSensitive);
    const QString revision = ollama && modelIndex >= 0
        ? ollamaModel->itemData(modelIndex).toJsonObject().value("digest").toString() : QString();
    return {{"image_input_enabled", imageInput->isChecked()}, {"model_revision", revision}, {"temperature", ollama ? ollamaTemperature->value() : 1.0}, {"num_ctx", ollama ? ollamaContext->value() : 8192},
        {"num_predict", ollama ? ollamaMaxTokens->value() : 5000}, {"context", QJsonObject{
            {"general_rules", generalRules->toPlainText()}, {"continuity", QJsonObject{
                {"enabled", continuityEnabled->isChecked()}, {"previous_pages", previousPages->value()},
                {"next_pages", nextPages->value()}, {"skip_empty", skipEmpty->isChecked()},
                {"skip_sfx_only", skipSfx->isChecked()}}}}}};
}

void TranslationSettings::save() {
    // Fail visibly before updating preferences when the OS credential operation fails.
    try {
        if (!saveKeys->isChecked()) moxzk::credentials::erase(credentialService_);
        else if (!ollamaKey->text().trimmed().isEmpty())
            moxzk::credentials::write(credentialService_, ollamaKey->text().trimmed());
    } catch (...) { throw std::runtime_error("Could not save Ollama credentials in Windows Credential Manager"); }
    store_->setValue("tools/translator", provider->currentData());
    store_->setValue("llm/general_translation_rules", generalRules->toPlainText());
    store_->setValue("llm/image_input_enabled", imageInput->isChecked());
    store_->setValue("llm/continuity_enabled", continuityEnabled->isChecked());
    store_->setValue("llm/previous_context_pages", previousPages->value());
    store_->setValue("llm/next_preview_pages", nextPages->value());
    store_->setValue("llm/skip_empty_context_pages", skipEmpty->isChecked());
    store_->setValue("llm/skip_sfx_only_context_pages", skipSfx->isChecked());
    store_->setValue("llm/ollama/mode", ollamaMode->currentData());
    store_->setValue("llm/ollama/host", ollamaHost->text().trimmed());
    store_->setValue("llm/ollama/model", ollamaModel->currentText().trimmed());
    store_->setValue("llm/ollama/temperature", ollamaTemperature->value());
    store_->setValue("llm/ollama/num_ctx", ollamaContext->value());
    store_->setValue("llm/ollama/num_predict", ollamaMaxTokens->value());
    store_->setValue("llm/ollama/timeout", ollamaTimeout->value());
    store_->setValue("llm/ollama/keep_alive", "5m");

    // General
    store_->setValue("language", languageCombo->currentText());
    store_->setValue("theme", themeCombo->currentText());

    // Tools
    store_->setValue("tools/detector", detectorCombo->currentText());
    store_->setValue("tools/use_gpu", useGpuCheck->isChecked());
    store_->setValue("tools/hd_strategy/strategy", hdStrategyCombo->currentText());
    store_->setValue("tools/hd_strategy/resize_limit", resizeLimitSpin->value());
    store_->setValue("tools/hd_strategy/crop_margin", cropMarginSpin->value());
    store_->setValue("tools/hd_strategy/crop_trigger_size", cropTriggerSpin->value());

    // Save & Export Policy
    store_->setValue("export/export_raw_text", exportRawText->isChecked());
    store_->setValue("export/export_translated_text", exportTranslatedText->isChecked());
    store_->setValue("export/export_inpainted_image", exportInpaintedImage->isChecked());
    store_->setValue("export/project_autosave_enabled", projectAutosaveEnabled->isChecked());
    store_->setValue("export/project_autosave_interval_min", projectAutosaveInterval->value());
    store_->setValue("export/project_autosave_folder", projectAutosaveFolder->text().trimmed());
    store_->remove("export/auto_save");
    store_->remove("export/archive_save_as");

    // Shortcuts
    store_->setValue("shortcuts/save_project", shortcutSaveProject->text().trimmed());
    store_->setValue("shortcuts/save_current_image", shortcutSaveCurrentImage->text().trimmed());
    store_->setValue("shortcuts/undo", shortcutUndo->text().trimmed());
    store_->setValue("shortcuts/redo", shortcutRedo->text().trimmed());
    store_->setValue("shortcuts/delete_selected_box", shortcutDeleteSelectedBox->text().trimmed());
    store_->setValue("shortcuts/restore_text_blocks", shortcutRestoreTextBlocks->text().trimmed());
    store_->setValue("shortcuts/toggle_brush_strokes", shortcutToggleBrushStrokes->text().trimmed());

    store_->remove("credentials");
    store_->setValue("credentials/save_keys", saveKeys->isChecked());
    if (saveKeys->isChecked()) {
        store_->setValue("credentials/Google Gemini_api_key", geminiKey->text().trimmed());
        store_->setValue("credentials/Custom_api_key", customKey->text().trimmed());
        store_->setValue("credentials/Custom_api_url", customUrl->text().trimmed());
        store_->setValue("credentials/Custom_model", customModel->text().trimmed());
    }
    store_->sync();
    if (store_->status() != QSettings::NoError) throw std::runtime_error("Could not save translation settings");
}

void TranslationSettings::selfTest() {
    if (!isolated_) throw std::runtime_error("Translation settings self-test requires an isolated store");
    QTemporaryDir dir;
    check(dir.isValid());
    {
        TranslationSettings models(dir.filePath("models.ini"));
        QComboBox toolbar;
        QJsonArray requests;
        models.modelAction = [&](const QJsonObject& action) { requests.append(action); };
        models.store_->setValue("unrelated/keep", "untouched");
        models.bindModelToolbar(&toolbar);
        check(requests.isEmpty() && models.modelRequestId_ == 0 && !models.modelsBusy());
        models.ollamaModel->setCurrentText("typed:synthetic");
        check(toolbar.currentText() == "typed:synthetic" && requests.isEmpty());
        models.ollamaRefresh->click();
        const double first = requests.last().toObject().value("request_id").toDouble();
        check(requests.size() == 1 && models.modelsBusy() && !models.ollamaRefresh->isEnabled()
            && !models.ollamaPull->isEnabled() && models.ollamaCancel->isEnabled()
            && requests.last().toObject().value("config").toObject() == models.ollamaConfig()
            && !requests.last().toObject().value("config").toObject().contains("provider"));
        const QJsonObject metadata{{"name", "installed:synthetic"}, {"digest", "sha256:synthetic"}, {"size", 1234}};
        models.updateModels({{"request_id", first}, {"status", "ready"}, {"busy", false},
            {"models", QJsonArray{metadata}}, {"capabilities", QJsonArray{"vision", "completion"}}});
        check(!models.modelsBusy() && models.ollamaModel->currentText() == "typed:synthetic"
            && toolbar.currentText() == "typed:synthetic"
            && models.ollamaModel->itemData(0).toJsonObject() == metadata
            && toolbar.itemData(0).toJsonObject() == metadata
            && models.ollamaStatus->text().contains("vision") && requests.size() == 1
            && models.imageInput->isEnabled()
            && !models.store_->contains("llm/ollama/model"));
        check(models.options().value("model_revision").toString().isEmpty());
        models.ollamaModel->setCurrentText("installed:synthetic");
        check(models.options().value("model_revision") == "sha256:synthetic");
        toolbar.setCurrentText("toolbar:synthetic");
        check(models.ollamaModel->currentText() == "toolbar:synthetic"
            && models.options().value("model_revision").toString().isEmpty()
            && models.store_->value("llm/ollama/model") == "toolbar:synthetic"
            && models.store_->value("unrelated/keep") == "untouched"
            && models.store_->allKeys().size() == 2 && requests.size() == 1);
        models.ollamaPull->click();
        const double pull = requests.last().toObject().value("request_id").toDouble();
        models.ollamaModel->setCurrentText("edited:synthetic");
        const double cancel = requests.last().toObject().value("request_id").toDouble();
        check(requests.size() == 3 && first < pull && pull < cancel && models.modelsBusy()
            && requests.last().toObject().value("action") == "models_cancel"
            && !models.ollamaCancel->isEnabled());
        models.ollamaHost->setText("http://synthetic.invalid");
        check(requests.size() == 3);
        models.updateModels({{"request_id", pull}, {"status", "ready"}, {"busy", false},
            {"models", QJsonArray{QJsonObject{{"name", "stale:synthetic"}}}}});
        check(models.modelsBusy() && models.ollamaModel->currentText() == "edited:synthetic"
            && models.ollamaModel->findText("stale:synthetic") < 0);
        models.updateModels({{"request_id", cancel}, {"status", "cancelling"}, {"busy", true}});
        check(models.modelsBusy() && !models.ollamaRefresh->isEnabled());
        models.updateModels({{"request_id", cancel}, {"status", "cancelled"}, {"busy", false}});
        check(!models.modelsBusy() && models.ollamaRefresh->isEnabled());
        models.ollamaMode->setCurrentIndex(models.ollamaMode->findData("cloud"));
        check(models.ollamaPull->isHidden() && models.ollamaModel->findText("gemma4:31b") >= 0
            && toolbar.currentText() == "edited:synthetic" && requests.size() == 3);
        models.provider->setCurrentIndex(models.provider->findData("Custom"));
        models.customModel->setText("custom:synthetic");
        check(toolbar.currentText() == "custom:synthetic" && !toolbar.isEnabled() && !toolbar.isEditable());
        check(models.options().value("model_revision").toString().isEmpty());
        models.ollamaRefresh->click();
        check(requests.size() == 4 && requests.last().toObject().value("config").toObject() == models.ollamaConfig());
        models.cancelModels();
        models.updateModels({{"request_id", static_cast<double>(models.modelRequestId_)}, {"status", "cancelled"}, {"busy", false}});
        models.provider->setCurrentIndex(models.provider->findData("Ollama"));
        models.ollamaMode->setCurrentIndex(models.ollamaMode->findData("remote"));
        check(toolbar.isEditable() && toolbar.isEnabled()
            && models.ollamaModel->findText("gemma4:31b") < 0
            && models.ollamaModel->currentText() == "edited:synthetic");
        const auto noVision = [&] {
            models.imageInput->setChecked(true);
            models.ollamaRefresh->click();
            models.updateModels({{"request_id", static_cast<double>(models.modelRequestId_)},
                {"status", "ready"}, {"busy", false}, {"capabilities", QJsonArray{"completion"}}});
            check(!models.imageInput->isEnabled() && !models.imageInput->isChecked()
                && !models.options().value("image_input_enabled").toBool()
                && !models.store_->contains("llm/image_input_enabled"));
        };
        noVision();
        models.ollamaModel->setCurrentText("vision:synthetic");
        check(models.imageInput->isEnabled());
        noVision();
        toolbar.setCurrentText("toolbar-vision:synthetic");
        check(models.imageInput->isEnabled());
        noVision();
        models.ollamaHost->setText("http://other.synthetic.invalid");
        check(models.imageInput->isEnabled());
        noVision();
        models.ollamaMode->setCurrentIndex(models.ollamaMode->findData("local"));
        check(models.imageInput->isEnabled());
        noVision();
        models.provider->setCurrentIndex(models.provider->findData("Custom"));
        check(models.imageInput->isEnabled());
        models.provider->setCurrentIndex(models.provider->findData("Ollama"));
        noVision();
        models.provider->setCurrentIndex(models.provider->findData("Gemini-3.8-Flash"));
        check(models.imageInput->isEnabled());
        models.provider->setCurrentIndex(models.provider->findData("Ollama"));
        models.imageInput->setChecked(true);
        models.ollamaRefresh->click();
        models.updateModels({{"request_id", static_cast<double>(models.modelRequestId_)},
            {"status", "ready"}, {"busy", false}, {"capabilities", QJsonArray{"vision"}}});
        check(models.imageInput->isEnabled() && models.imageInput->isChecked()
            && models.options().value("image_input_enabled").toBool()
            && !models.store_->contains("llm/image_input_enabled"));
    }
    TranslationSettings test(dir.filePath("settings.ini"));
    check(test.provider->currentData() == "Ollama" && test.ollamaContext->value() == 8192
        && test.ollamaMaxTokens->value() == 5000 && test.ollamaTimeout->value() == 300
        && test.ollamaTemperature->value() == 0.2 && test.continuityEnabled->isChecked()
        && test.previousPages->value() == 3 && test.nextPages->value() == 1
        && test.skipEmpty->isChecked() && test.skipSfx->isChecked() && !test.saveKeys->isChecked()
        && !test.imageInput->isChecked() && !test.options().value("image_input_enabled").toBool()
        && test.languageCombo->currentText() == "English" && test.themeCombo->currentText() == "Dark"
        && test.detectorCombo->currentText() == "RT-DETR-v2" && test.useGpuCheck->isChecked()
        && test.hdStrategyCombo->currentText() == "Resize" && test.resizeLimitSpin->value() == 960
        && test.cropMarginSpin->value() == 512 && test.cropTriggerSpin->value() == 512
        && !test.exportRawText->isChecked() && !test.exportTranslatedText->isChecked()
        && !test.exportInpaintedImage->isChecked() && !test.projectAutosaveEnabled->isChecked()
        && test.projectAutosaveInterval->value() == 3 && test.projectAutosaveFolder->text().isEmpty()
        && test.shortcutSaveProject->text() == "Ctrl+S" && test.shortcutSaveCurrentImage->text() == "Ctrl+E"
        && test.shortcutUndo->text() == "Ctrl+Z" && test.shortcutRedo->text() == "Ctrl+Y"
        && test.shortcutDeleteSelectedBox->text() == "Delete"
        && test.shortcutRestoreTextBlocks->text() == "Ctrl+Shift+R"
        && test.shortcutToggleBrushStrokes->text() == "Ctrl+D");
    try {
        test.store_->setValue("unrelated/keep", "untouched");
        test.store_->setValue("llm/extra_context", "legacy story");
        test.store_->setValue("llm/image_input_enabled", true);
        {
            TranslationSettings legacy(dir.filePath("settings.ini"));
            check(legacy.imageInput->isChecked() && legacy.imageInput->isEnabled());
        }
        test.imageInput->setChecked(true);
        for (bool maximum : {false, true}) {
            test.ollamaTemperature->setValue(maximum ? 2 : 0);
            for (QSpinBox* input : {test.ollamaContext, test.ollamaMaxTokens, test.ollamaTimeout,
                                    test.previousPages, test.nextPages})
                input->setValue(maximum ? input->maximum() : input->minimum());
            test.generalRules->setPlainText(QString::fromUtf8("Synthetic ไทย"));
            test.ollamaModel->setCurrentText("typed:synthetic");
            test.save();
            TranslationSettings loaded(dir.filePath("settings.ini"));
            check(loaded.options() == test.options() && loaded.ollamaTimeout->value() == test.ollamaTimeout->value()
                && loaded.ollamaModel->currentText() == "typed:synthetic");
        }
        test.saveKeys->setChecked(true);
        test.ollamaKey->setText("synthetic-ollama");
        test.geminiKey->setText("synthetic-gemini");
        test.customKey->setText("synthetic-custom");
        test.customUrl->setText("http://localhost:9999/v1");
        test.customModel->setText("synthetic-model");

        test.languageCombo->setCurrentText(QString::fromUtf8("ภาษาไทย"));
        test.themeCombo->setCurrentText("Light");
        test.detectorCombo->setCurrentText("RT-DETR-v2");
        test.useGpuCheck->setChecked(false);
        test.hdStrategyCombo->setCurrentText("Crop");
        test.cropMarginSpin->setValue(256);
        test.cropTriggerSpin->setValue(128);
        test.exportRawText->setChecked(true);
        test.exportTranslatedText->setChecked(true);
        test.exportInpaintedImage->setChecked(true);
        test.projectAutosaveEnabled->setChecked(true);
        test.projectAutosaveInterval->setValue(15);
        test.projectAutosaveFolder->setText("C:/saves");
        test.shortcutSaveProject->setText("Ctrl+Alt+S");

        test.save();
        {
            TranslationSettings loaded(dir.filePath("settings.ini"));
            check(loaded.ollamaKey->text() == "synthetic-ollama" && loaded.geminiKey->text() == "synthetic-gemini"
                && loaded.customKey->text() == "synthetic-custom" && loaded.customUrl->text() == test.customUrl->text()
                && loaded.customModel->text() == "synthetic-model"
                && loaded.languageCombo->currentText() == QString::fromUtf8("ภาษาไทย")
                && loaded.themeCombo->currentText() == "Light"
                && loaded.detectorCombo->currentText() == "RT-DETR-v2"
                && !loaded.useGpuCheck->isChecked()
                && loaded.hdStrategyCombo->currentText() == "Crop"
                && loaded.cropMarginSpin->value() == 256
                && loaded.cropTriggerSpin->value() == 128
                && loaded.exportRawText->isChecked()
                && loaded.exportTranslatedText->isChecked()
                && loaded.exportInpaintedImage->isChecked()
                && loaded.projectAutosaveEnabled->isChecked()
                && loaded.projectAutosaveInterval->value() == 15
                && loaded.projectAutosaveFolder->text() == "C:/saves"
                && loaded.shortcutSaveProject->text() == "Ctrl+Alt+S");
        }
        test.shortcutsReset->click();
        check(test.shortcutSaveProject->text() == "Ctrl+S");
        test.ollamaKey->clear();
        test.save();
        check(moxzk::credentials::read(test.credentialService_) == "synthetic-ollama");
        test.ollamaMode->setCurrentIndex(test.ollamaMode->findData("cloud"));
        check(test.config()["config"].toObject()["api_key"] == "synthetic-ollama");
        test.ollamaKey->setText("synthetic-entered");
        check(test.config()["config"].toObject()["api_key"] == "synthetic-entered");
        check(test.config()["config"].toObject()["host"] == "https://ollama.com");
        test.ollamaMode->setCurrentIndex(test.ollamaMode->findData("local"));
        check(test.config()["config"].toObject()["api_key"].toString().isEmpty());
        check(test.config()["config"].toObject()["host"] == "http://localhost:11434");
        test.ollamaMode->setCurrentIndex(test.ollamaMode->findData("remote"));
        test.ollamaHost->setText("https://synthetic.example:11434");
        test.ollamaMode->setCurrentIndex(test.ollamaMode->findData("local"));
        test.ollamaMode->setCurrentIndex(test.ollamaMode->findData("remote"));
        check(test.config()["config"].toObject()["host"] == "https://synthetic.example:11434");
        test.provider->setCurrentIndex(test.provider->findData("Custom"));
        check(test.options()["temperature"] == 1.0 && test.options()["num_ctx"] == 8192
            && test.options()["num_predict"] == 5000);
        test.saveKeys->setChecked(false);
        test.save();
        check(moxzk::credentials::read(test.credentialService_).isEmpty());
        check(!test.store_->contains("credentials/Custom_api_key") && !test.store_->contains("credentials/Google Gemini_api_key")
            && !test.store_->contains("credentials/Custom_api_url") && !test.store_->contains("credentials/Custom_model")
            && test.store_->value("unrelated/keep") == "untouched"
            && test.store_->value("llm/extra_context") == "legacy story"
            && test.store_->value("llm/image_input_enabled").toBool());
        test.store_->setValue("tools/translator", "Gemini-2.5-Pro");
        test.store_->sync();
        TranslationSettings alias(dir.filePath("settings.ini"));
        check(alias.provider->currentData() == "Gemini-2.5-Pro"
            && alias.config()["provider"] == "Gemini"
            && alias.config()["config"].toObject()["model"] == "Gemini-2.5-Pro");
        alias.save();
        check(alias.store_->value("tools/translator") == "Gemini-2.5-Pro");
    } catch (...) {
        moxzk::credentials::erase(test.credentialService_);
        throw;
    }
}
