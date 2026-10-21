#pragma once

#include <QObject>
#include <QJsonObject>
#include <QString>
#include <QPointer>
#include <functional>

class QCheckBox;
class QComboBox;
class QDoubleSpinBox;
class QLineEdit;
class QLabel;
class QPushButton;
class QPlainTextEdit;
class QSettings;
class QSpinBox;
class QWidget;

class TranslationSettings final : public QObject {
public:
    explicit TranslationSettings(const QString& iniPath, QObject* parent = nullptr);
    ~TranslationSettings() override;
    // Input-only credentials DTO: never put this object into normal frame/state or logs.
    QJsonObject config() const;
    QJsonObject ollamaConfig() const;
    QJsonObject options() const;
    void updateModels(const QJsonObject& status);
    void bindModelToolbar(QComboBox* combo);
    bool modelsBusy() const { return modelsBusy_; }
    void cancelModels();
    std::function<void(const QJsonObject&)> modelAction;
    void save();
    void selfTest();

    QSettings* store() const { return store_; }

    QComboBox *provider, *ollamaMode, *ollamaModel;
    QPushButton *ollamaRefresh, *ollamaPull, *ollamaCancel;
    QLabel* ollamaStatus;
    QWidget *llmPage, *credentialsPage;
    QLineEdit *ollamaHost, *ollamaKey, *geminiKey, *customKey, *customUrl, *customModel;
    QPlainTextEdit* generalRules;
    QDoubleSpinBox* ollamaTemperature;
    QSpinBox *ollamaContext, *ollamaMaxTokens, *ollamaTimeout, *previousPages, *nextPages;
    QCheckBox *imageInput, *continuityEnabled, *skipEmpty, *skipSfx, *saveKeys;
    QString loadWarning;

    // General
    QWidget* generalPage = nullptr;
    QComboBox *languageCombo = nullptr, *themeCombo = nullptr;

    // Tools
    QComboBox *detectorCombo = nullptr, *hdStrategyCombo = nullptr;
    QCheckBox *useGpuCheck = nullptr;
    QSpinBox *resizeLimitSpin = nullptr, *cropMarginSpin = nullptr, *cropTriggerSpin = nullptr;

    // Save & Export Policy
    QWidget* saveExportPage = nullptr;
    QCheckBox *exportRawText = nullptr, *exportTranslatedText = nullptr, *exportInpaintedImage = nullptr;
    QCheckBox *projectAutosaveEnabled = nullptr;
    QSpinBox *projectAutosaveInterval = nullptr;
    QLineEdit *projectAutosaveFolder = nullptr;

    // Shortcuts
    QWidget* shortcutsPage = nullptr;
    QLineEdit *shortcutSaveProject = nullptr, *shortcutSaveCurrentImage = nullptr;
    QLineEdit *shortcutUndo = nullptr, *shortcutRedo = nullptr;
    QLineEdit *shortcutDeleteSelectedBox = nullptr, *shortcutRestoreTextBlocks = nullptr;
    QLineEdit *shortcutToggleBrushStrokes = nullptr;
    QPushButton *shortcutsReset = nullptr;

private:
    QSettings* store_;
    QString credentialService_;
    bool isolated_;
    QPointer<QComboBox> modelToolbar_;
    quint64 modelRequestId_ = 0;
    bool modelsBusy_ = false;
    bool modelsCancelling_ = false;
    void requestModels(const QString& action);
    void syncModelControls();
    void syncModelToolbar();
    void syncCloudSuggestions();
};
