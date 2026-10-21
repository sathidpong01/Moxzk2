#include "editor.h"
#include "settings.hpp"
#include "credentials.hpp"
#include <QtCore/QSettings>
#include <QtWidgets/QApplication>
#include <QtWidgets/QMainWindow>
#include <QtWidgets/QListWidget>
#include <QtWidgets/QGraphicsView>
#include <QtWidgets/QGraphicsRectItem>
#include <QtWidgets/QGraphicsPathItem>
#include <QtWidgets/QGraphicsTextItem>
#include <QtWidgets/QGraphicsSimpleTextItem>
#include <QtWidgets/QGraphicsPixmapItem>
#include <QtWidgets/QGraphicsSceneMouseEvent>
#include <QtWidgets/QTextEdit>
#include <QtWidgets/QPlainTextEdit>
#include <QtWidgets/QSplitter>
#include <QtWidgets/QFormLayout>
#include <QtWidgets/QDoubleSpinBox>
#include <QtWidgets/QPushButton>
#include <QtWidgets/QFontComboBox>
#include <QtWidgets/QComboBox>
#include <QtWidgets/QColorDialog>
#include <QtWidgets/QToolBar>
#include <QtWidgets/QToolButton>
#include <QtWidgets/QTabWidget>
#include <QtWidgets/QStackedWidget>
#include <QtWidgets/QScrollArea>
#include <QtWidgets/QGroupBox>
#include <QtWidgets/QDialog>
#include <QtWidgets/QDialogButtonBox>
#include <QtWidgets/QStyle>
#include <QtWidgets/QFileDialog>
#include <QtWidgets/QStatusBar>
#include <QtWidgets/QMessageBox>
#include <QtWidgets/QLabel>
#include <QtWidgets/QLineEdit>
#include <QtWidgets/QCheckBox>
#include <QtWidgets/QSpinBox>
#include <QtWidgets/QButtonGroup>
#include <QtWidgets/QProgressBar>
#include <QtWidgets/QProgressDialog>
#include <QtWidgets/QSlider>
#include <QtWidgets/QTreeWidget>
#include <QtWidgets/QTreeWidgetItem>
#include <QtWidgets/QFrame>
#include <QtGui/QWheelEvent>
#include <QtGui/QMouseEvent>
#include <QtGui/QTextCursor>
#include <QtGui/QPainter>
#include <QtGui/QCloseEvent>
#include <QtGui/QInputMethodEvent>
#include <QtGui/QInputMethod>
#include <QtGui/QAction>
#include <QtGui/QTextBlockFormat>
#include <QtWidgets/QHBoxLayout>
#include <QtGui/QTextCharFormat>
#include <QtGui/QFontDatabase>
#include <QtGui/QFontInfo>
#include <QtCore/QJsonDocument>
#include <QtCore/QJsonObject>
#include <QtCore/QJsonArray>
#include <QtCore/QTimer>
#include <QtCore/QSignalBlocker>
#include <QtCore/QSet>
#include <QtCore/QRegularExpression>
#include <QtCore/QUuid>
#include <QtCore/QThread>
#include <QtCore/QEventLoop>
#include <QtCore/QFileInfo>
#include <QtCore/QDir>
#include <algorithm>
#include <cmath>
#include <functional>
#include <stdexcept>
#include <cstdio>
#include <cstring>

static QJsonObject parse(const char *bytes, size_t length) {
    if (!bytes || length > 8 * 1024 * 1024) throw std::runtime_error("invalid editor JSON size");
    QJsonParseError error;
    auto value = QJsonDocument::fromJson(QByteArray(bytes, length), &error);
    if (error.error != QJsonParseError::NoError || !value.isObject()) throw std::runtime_error("invalid editor JSON");
    return value.object();
}

static void restoreProcessingTools(QComboBox *ocr, QComboBox *cleaner, QSettings *store) {
    int index=ocr->findData(store->value("tools/native_ocr_route").toString());
    if(index<0) {
        auto legacy=store->value("tools/ocr","Default").toString();
        if(legacy.startsWith("Windows OneOCR",Qt::CaseInsensitive)) legacy="oneocr";
        index=ocr->findData(legacy);
    }
    ocr->setCurrentIndex(std::max(0,index));
    index=cleaner->findData(store->value("tools/inpainter","LaMa").toString().toLower());
    cleaner->setCurrentIndex(std::max(0,index));
}

static void saveProcessingTools(QComboBox *ocr, QComboBox *cleaner, QSettings *store) {
    const auto route=ocr->currentData().toString();
    store->setValue("tools/native_ocr_route",route);
    store->setValue("tools/ocr",route=="oneocr" ? "Windows OneOCR" : "Default");
    store->setValue("tools/inpainter",cleaner->currentText());
}

class Proxy final : public QGraphicsRectItem {
public:
    QString id;
    QString plain;
    std::function<void(QJsonObject)> send;
    std::function<void()> onDoubleClick;
    QPointF before;
    Proxy(const QRectF &rect) : QGraphicsRectItem(rect) {
        setFlags(ItemIsSelectable | ItemIsMovable);
        setBrush(Qt::NoBrush); setPen(Qt::NoPen);
    }
    void paint(QPainter *painter, const QStyleOptionGraphicsItem *, QWidget *) override {
        if (isSelected()) { painter->setPen(QPen(QColor("#168bdd"), 1, Qt::DashLine)); painter->drawRect(rect()); }
    }
    void mousePressEvent(QGraphicsSceneMouseEvent *event) override {
        before = pos(); QGraphicsRectItem::mousePressEvent(event);
    }
    void mouseDoubleClickEvent(QGraphicsSceneMouseEvent *event) override {
        QGraphicsRectItem::mouseDoubleClickEvent(event);
        if (onDoubleClick) onDoubleClick();
    }
    void mouseReleaseEvent(QGraphicsSceneMouseEvent *event) override {
        QGraphicsRectItem::mouseReleaseEvent(event);
        if (pos() == before) return;
        const auto delta = pos() - before;
        const auto action = QJsonObject{{"action", "move"}, {"id", id}, {"previous_plain_text",plain}, {"delta", QJsonArray{delta.x(), delta.y()}}};
        auto callback = send;
        QTimer::singleShot(0, [callback, action]() { callback(action); });
    }
};

class RegionOverlay final : public QGraphicsRectItem {
public:
    std::function<void()> selectRegion;
    int index=-1;
    explicit RegionOverlay(const QRectF &rect) : QGraphicsRectItem(rect) { setAcceptedMouseButtons(Qt::LeftButton); }
protected:
    void mousePressEvent(QGraphicsSceneMouseEvent *event) override { event->accept(); }
    void mouseReleaseEvent(QGraphicsSceneMouseEvent *event) override {
        event->accept();
        const auto callback=selectRegion;
        QTimer::singleShot(0, [callback]() { callback(); });
    }
};

class ComposingTextEdit final : public QTextEdit {
public:
    bool composing=false;
protected:
    void inputMethodEvent(QInputMethodEvent *event) override {
        composing=!event->preeditString().isEmpty();
        QTextEdit::inputMethodEvent(event);
    }
};

class Editor;

class CanvasView final : public QGraphicsView {
public:
    Editor *editor = nullptr;
    using QGraphicsView::QGraphicsView;
protected:
    void wheelEvent(QWheelEvent *event) override {
        if (event->modifiers() & Qt::ControlModifier) {
            const double factor = event->angleDelta().y() > 0 ? 1.25 : 1.0 / 1.25;
            scale(factor, factor);
            event->accept();
        } else {
            QGraphicsView::wheelEvent(event);
        }
    }
    void mousePressEvent(QMouseEvent *event) override;
    void mouseMoveEvent(QMouseEvent *event) override;
    void mouseReleaseEvent(QMouseEvent *event) override;
};

class Editor final : public QMainWindow {
public:
    MoxzkEditorCallback callback; void *context;
    QListWidget *pages, *objects;
    QGraphicsScene *scene; QGraphicsView *view;
    ComposingTextEdit *text, *source;
    QGroupBox *typographyControls;
    QDoubleSpinBox *x, *y, *width, *rotation;
    QFontComboBox *family;
    QDoubleSpinBox *pointSize, *spacing;
    QComboBox *alignment, *direction;
    QCheckBox *outlineCheckbox;
    QPushButton *outlineColorButton;
    QDoubleSpinBox *outlineWidth;
    QLabel *emotionStatus;
    QPushButton *fontAutoButton;
    QToolButton *box_button;
    QToolButton *pan_button;
    QComboBox *sourceLanguage, *targetLanguage;
    QPushButton *allLanguages;
    QPushButton *apply;
    QAction *undoAction, *redoAction;
    QAction *addTextAction, *removeTextAction;
    QAction *detectAction, *ocrAction, *translateAction, *cleanAction, *cancelAction, *runAllAction;
    QComboBox *ocrEngine, *cleaner;
    QDialog *settingsDialog;
    TranslationSettings *translationSettings;
    QAction *settingsAction;
    QTimer *pollTimer;
    QTimer *modelPollTimer;
    QComboBox *modelToolbar;
    QLabel *regionCount;
    QLineEdit *searchFind=nullptr, *searchReplacement=nullptr;
    QComboBox *searchScope=nullptr, *searchField=nullptr;
    QToolButton *searchCase=nullptr, *searchWord=nullptr, *searchRegex=nullptr, *searchPreserve=nullptr;
    QTreeWidget *searchTree=nullptr;
    QLabel *searchSummaryLabel=nullptr;
    QPushButton *searchReplaceOne=nullptr, *searchReplaceAll=nullptr;
    QTimer *searchTimer=nullptr;
    QJsonObject searchState;
    ComposingTextEdit *storyRules=nullptr, *storyGlossary=nullptr, *storyNotes=nullptr;
    QLabel *storyGlossaryStatus=nullptr, *storyStatus=nullptr;
    QPushButton *storyApply=nullptr;
    QTextEdit *storyMemory=nullptr;
    QCheckBox *storyAuto=nullptr;
    QLabel *storyMemoryStatus=nullptr;
    QPushButton *storyRebuild=nullptr,*storyClear=nullptr;
    bool storyDirty=false;
    QList<QAction *> projectActions;
    QJsonObject state, selected;
    QJsonObject modelState;
    QTabWidget *tabs = nullptr;
    QProgressBar *progressBar = nullptr;
    QPointer<QProgressDialog> exportProgressDialog;
    int simulateExportCancelAt = -1;

    int onExportProgress(size_t current, size_t total) {
        if (simulateExportCancelAt >= 0 && static_cast<int>(current) >= simulateExportCancelAt) {
            if (exportProgressDialog) {
                exportProgressDialog->cancel();
                delete exportProgressDialog;
                exportProgressDialog = nullptr;
            }
            return 1;
        }
        if (!exportProgressDialog) {
            exportProgressDialog = new QProgressDialog(
                QString::fromUtf8("Exporting checked pages to ZIP... / กำลังส่งออกหน้าลงไฟล์ ZIP..."),
                QString::fromUtf8("Cancel / ยกเลิก"),
                0,
                static_cast<int>(total),
                this
            );
            exportProgressDialog->setWindowTitle(QString::fromUtf8("Export Progress / ความคืบหน้าการส่งออก"));
            exportProgressDialog->setWindowModality(Qt::WindowModal);
            exportProgressDialog->setMinimumDuration(0);
            exportProgressDialog->setValue(0);
            if (testAttribute(Qt::WA_DontShowOnScreen)) {
                exportProgressDialog->setAttribute(Qt::WA_DontShowOnScreen, true);
            }
            exportProgressDialog->show();
        }
        exportProgressDialog->setMaximum(static_cast<int>(total));
        exportProgressDialog->setValue(static_cast<int>(current));
        QApplication::processEvents();
        if (exportProgressDialog->wasCanceled()) {
            delete exportProgressDialog;
            exportProgressDialog = nullptr;
            return 1;
        }
        if (current >= total) {
            delete exportProgressDialog;
            exportProgressDialog = nullptr;
        }
        return 0;
    }
    QAction *searchRailAction = nullptr;
    QToolButton *searchRailBtn = nullptr;
    QPushButton *rememberCorrection = nullptr;
    QLabel *correctionStatus=nullptr;
    bool correctionReviewOpen=false;
    QJsonValue scheduledCorrectionToken,scheduledCorrectionEpoch;
    QToolButton *brushButton = nullptr;
    QToolButton *eraserButton = nullptr;
    QToolButton *repairButton = nullptr;
    QString currentDrawingTool;
    QColor repairColor = QColor(255, 255, 255);
    QList<QGraphicsPathItem *> strokeItems;
    QGraphicsPathItem *currentStrokeItem = nullptr;
    QPainterPath currentStrokePath;
    QSlider *brushSlider = nullptr;
    QToolButton *fontImportBtn = nullptr;
    QJsonArray outlines;
    QString selectedId;
    QString selectedPlain;
    bool loading = false, textDirty = false, sourceDirty = false;
    int selectedRegion = -1;
    QJsonValue selectedRegionId;
    bool closeWhenIdle = false;
    QSet<QString> changedGeometry;
    bool storyComposing() const {return (storyRules&&storyRules->composing) || (storyGlossary&&storyGlossary->composing) || (storyNotes&&storyNotes->composing);}
    bool pending() const { return text->composing || source->composing || textDirty || sourceDirty || !changedGeometry.isEmpty() || storyDirty || storyComposing(); }
    bool commitStory() {
        if(!storyDirty) return true;
        const QJsonObject values{{"rules",storyRules->toPlainText()},{"glossary",storyGlossary->toPlainText()},{"notes",storyNotes->toPlainText()}};
        storyDirty=false;
        if(!send({{"action","story_context"},{"context",values}})) {storyDirty=true;return false;}
        return true;
    }
    QListWidgetItem *object(const QString &id) const {
        for(int i=0;i<objects->count();++i) if(objects->item(i)->data(Qt::UserRole).toString()==id) return objects->item(i);
        return nullptr;
    }
    int failures = 0;

    void correctionAvailability() {
        if(!rememberCorrection || !correctionStatus)return;
        const auto correction=state.value("correction").toObject();
        const auto target=correction.value("targets").toObject().value(selectedId).toObject();
        rememberCorrection->setEnabled(!state.value("busy").toBool() && !correctionReviewOpen
            && !selectedId.isEmpty() && target.value("eligible").toBool());
        correctionStatus->setText(target.value("error").toString(correction.value("message").toString()));
    }
    bool currentCorrectionReview(const QJsonObject &review) const {
        const auto target=review.value("target").toObject();
        return !pending() && !state.value("busy").toBool()
            && state.value("correction").toObject().value("review").toObject()==review
            && state.value("project_epoch")==review.value("epoch") && state.value("revision")==review.value("revision")
            && selectedId==target.value("object_id").toString()
            && selectedRegion==target.value("block_index").toInt(-1)
            && source->toPlainText()==target.value("source").toString()
            && text->toPlainText()==target.value("after").toString();
    }
    void scheduleCorrectionReview() {
        const auto review=state.value("correction").toObject().value("review").toObject();
        if(correctionReviewOpen || !review.value("token").isDouble())return;
        if(scheduledCorrectionToken==review.value("token") && scheduledCorrectionEpoch==review.value("epoch"))return;
        scheduledCorrectionToken=review.value("token");scheduledCorrectionEpoch=review.value("epoch");
        // Opening a modal during the synchronous Rust update would permit nested mutable callbacks.
        QTimer::singleShot(0,this,[this,review]() {
            const auto cancel=[this,&review]() {
                if(state.value("correction").toObject().value("review").toObject().value("token")==review.value("token"))
                    send({{"action","correction_cancel"},{"token",review.value("token")},
                        {"epoch",review.value("epoch")},{"revision",review.value("revision")}});
            };
            if(!currentCorrectionReview(review)){cancel();return;}
            correctionReviewOpen=true;correctionAvailability();
            const auto target=review.value("target").toObject(),suggestion=review.value("suggestion").toObject();
            QDialog dialog(this);dialog.setObjectName("correctionReviewDialog");
            dialog.setWindowTitle(QString::fromUtf8("Remember correction / จดจำการแก้ไข"));dialog.resize(600,520);
            auto *layout=new QVBoxLayout(&dialog);
            auto *example=new QPlainTextEdit;example->setReadOnly(true);
            example->setPlainText(QString("Source:\n%1\n\nPrevious translation:\n%2\n\nYour correction:\n%3")
                .arg(target.value("source").toString(),target.value("before").toString(),target.value("after").toString()));
            layout->addWidget(example,1);
            auto *hint=new QLabel(QString::fromUtf8("Check who speaks to whom and when this applies. Keep unknown details uncertain.\nตรวจผู้พูด ผู้ฟัง และบริบทก่อนบันทึก เก็บความไม่แน่นอนไว้"));hint->setWordWrap(true);layout->addWidget(hint);
            auto *destination=new QComboBox;destination->setObjectName("correctionDestination");
            destination->addItem("Story notes / บันทึกเรื่อง","note");destination->addItem("Glossary / คำศัพท์","glossary");
            destination->setCurrentIndex(destination->findData(suggestion.value("kind").toString()));layout->addWidget(destination);
            auto *draft=new QPlainTextEdit;draft->setObjectName("correctionDraft");draft->setPlainText(suggestion.value("text").toString());layout->addWidget(draft,1);
            auto *status=new QLabel;status->setObjectName("correctionReviewStatus");status->setWordWrap(true);layout->addWidget(status);
            auto *buttons=new QDialogButtonBox(QDialogButtonBox::Save|QDialogButtonBox::Cancel);layout->addWidget(buttons);
            buttons->button(QDialogButtonBox::Save)->setObjectName("correctionSave");
            connect(buttons,&QDialogButtonBox::rejected,&dialog,&QDialog::reject);
            connect(buttons,&QDialogButtonBox::accepted,&dialog,[&]() {
                if(!currentCorrectionReview(review)){dialog.reject();return;}
                const auto body=draft->toPlainText().trimmed();
                if(body.isEmpty() || body.toUcs4().size()>1000) {
                    status->setText("Enter one guideline of 1–1000 characters / ใส่คำแนะนำ 1–1000 ตัวอักษร");return;
                }
                if(send({{"action","correction_accept"},{"token",review.value("token")},{"epoch",review.value("epoch")},
                    {"revision",review.value("revision")},{"id",selectedId},{"plain",text->toPlainText()},
                    {"suggestion",QJsonObject{{"kind",destination->currentData().toString()},{"text",body}}}}))dialog.accept();
                else status->setText("Could not save this guideline. Check the glossary or status message. / ตรวจคำศัพท์และข้อความแจ้งข้อผิดพลาด");
            });
            const int result=dialog.exec();
            correctionReviewOpen=false;
            if(result!=QDialog::Accepted)cancel();
            correctionAvailability();
        });
    }

    QJsonObject searchOptions() const {
        return {{"query",searchFind->text()},{"replacement",searchReplacement->text()},
            {"scope",searchScope->currentData().toString()},{"field",searchField->currentData().toString()},
            {"match_case",searchCase->isChecked()},{"whole_word",searchWord->isChecked()},
            {"regex",searchRegex->isChecked()},{"preserve_case",searchPreserve->isChecked()}};
    }
    void scheduleSearch() {
        searchReplaceOne->setEnabled(false); searchReplaceAll->setEnabled(false);
        searchTimer->start();
    }
    void querySearch() {
        if(pending() && !commit()) {searchTimer->start();return;}
        searchTimer->stop();
        if(state.value("page_count").toInt()==0) {
            searchUpdated({{"status","ready"},{"matches",QJsonArray{}},{"message","0 matches"}});return;
        }
        send({{"action","search_query"},{"options",searchOptions()}});
    }
    void navigateSearch(int index) {
        if(index<0 || index>=searchTree->topLevelItemCount() || (pending() && !commit())) return;
        send({{"action","search_navigate"},{"generation",searchState.value("generation")},{"hit",index}});
    }
    void replaceSearch(bool all) {
        if(pending() && !commit()) {scheduleSearch();return;}
        const int index=searchTree->indexOfTopLevelItem(searchTree->currentItem());
        if(!all && index<0) return;
        searchTimer->stop();
        send({{"action",all?"search_replace_all":"search_replace"},{"generation",searchState.value("generation")},
            {"hit",index},{"replacement",searchReplacement->text()}});
    }
    void searchUpdated(const QJsonObject &result) {
        if(result.value("status")=="activate") {
            const auto hit=result.value("hit").toObject();
            selectRegion(hit.value("block_index").toInt(-1));
            auto *editor=hit.value("field")=="source"?source:text;
            const int start=hit.value("document_start_utf16").toInt(hit.value("start_utf16").toInt());
            const int end=hit.value("document_end_utf16").toInt(hit.value("end_utf16").toInt());
            if(start>=0 && start<end && end<editor->document()->characterCount()) {
                auto cursor=editor->textCursor();cursor.setPosition(start);cursor.setPosition(end,QTextCursor::KeepAnchor);
                editor->setTextCursor(cursor);editor->ensureCursorVisible();
            }
            if(auto *item=scene->selectedItems().value(0,nullptr)) view->ensureVisible(item);
            return;
        }
        searchState=result;
        QSignalBlocker blocker(searchTree);
        const int oldIndex=searchTree->indexOfTopLevelItem(searchTree->currentItem());
        searchTree->clear();
        for(const auto &value:result.value("matches").toArray()) {
            const auto hit=value.toObject();
            auto *row=new QTreeWidgetItem(searchTree);
            row->setText(0,QString("%1 / %2 · %3").arg(hit.value("ordinal").toInt()+1).arg(hit.value("block_index").toInt()+1).arg(hit.value("field").toString()));
            row->setText(1,hit.value("preview").toString());row->setToolTip(1,hit.value("matched").toString());
        }
        const int active=result.value("active_index").toInt(std::max(0,oldIndex));
        if(searchTree->topLevelItemCount()) searchTree->setCurrentItem(searchTree->topLevelItem(std::min(active,searchTree->topLevelItemCount()-1)));
        searchSummaryLabel->setText(result.value("message").toString());
        searchReplaceOne->setEnabled(searchTree->topLevelItemCount()>0);
        searchReplaceAll->setEnabled(searchTree->topLevelItemCount()>0);
    }

    void modelAvailability() {
        const bool busy=state.value("busy").toBool() || translationSettings->modelsBusy();
        translateAction->setEnabled(state.value("page_count").toInt()>0 && !state.value("regions").toArray().isEmpty() && !busy);
        modelToolbar->setEnabled(!busy && translationSettings->provider->currentData()=="Ollama" && modelToolbar->count()>0);
    }
    void modelsUpdated(const QJsonObject &status) {
        modelState=status;
        translationSettings->updateModels(status);
        if(translationSettings->modelsBusy()) modelPollTimer->start(); else modelPollTimer->stop();
        modelAvailability();
        if(closeWhenIdle && !state.value("busy").toBool() && !translationSettings->modelsBusy()) {
            closeWhenIdle=false; QTimer::singleShot(0,this,[this]() {close();});
        }
    }

    bool send(const QJsonObject &action) {
        const auto bytes = QJsonDocument(action).toJson(QJsonDocument::Compact);
        if (callback(context, bytes.constData(), bytes.size()) != 0) { ++failures; return false; }
        return true;
    }
    void loadLanguages() {
        for(const auto &pair:QList<QPair<QComboBox *,QString>>{{sourceLanguage,state.value("source_lang").toString("Auto")},{targetLanguage,state.value("target_lang").toString("Thai")}}) {
            QSignalBlocker blocker(pair.first);
            if(pair.first->findData(pair.second)<0) pair.first->addItem(pair.second,pair.second);
            pair.first->setCurrentIndex(pair.first->findData(pair.second));
            pair.first->setEnabled(state.value("page_count").toInt()>0);
        }
        allLanguages->setEnabled(state.value("page_count").toInt()>0);
    }
    void changeLanguages(bool all) {
        const auto from=sourceLanguage->currentData().toString(), to=targetLanguage->currentData().toString();
        if(pending() && !commit()) { loadLanguages(); return; }
        if(!send({{"action","languages"},{"source_lang",from},{"target_lang",to},{"all_pages",all}})) loadLanguages();
    }
    void inputDirection() {
        const auto target=state.value("target_lang").toString();
        auto option=text->document()->defaultTextOption();
        option.setTextDirection(target=="Arabic" || target=="Hebrew" || target=="Persian" ? Qt::RightToLeft : Qt::LeftToRight);
        text->document()->setDefaultTextOption(option);
    }
    bool commit() {
        if(text->composing || source->composing || storyComposing()) {
            QGuiApplication::inputMethod()->commit();
            if(text->composing || source->composing || storyComposing()) return false;
        }
        if(!textDirty && !sourceDirty && changedGeometry.isEmpty()) return commitStory();
        if(selectedId.isEmpty()) {
            if(selectedRegion<0) return false;
            QJsonObject action{{"action","edit_region_text"},{"index",selectedRegion},{"expected_object_id",selectedRegionId}};
            if(sourceDirty) action["source_text"]=source->toPlainText();
            if(textDirty) action["translation"]=text->toPlainText();
            return send(action) && commitStory();
        }
        QJsonObject fields;
        if(changedGeometry.contains("x") || changedGeometry.contains("y")) {
            auto position=selected.value("position").toArray();
            if(position.size()!=2) return false;
            if(changedGeometry.contains("x")) position[0]=x->value();
            if(changedGeometry.contains("y")) position[1]=y->value();
            fields["position"]=position;
        }
        if(changedGeometry.contains("width")) fields["width"]=width->value();
        if(changedGeometry.contains("rotation")) fields["rotation"]=rotation->value();
        QJsonObject action{{"action", "edit"}, {"id", selectedId}, {"previous_plain_text",selectedPlain}, {"fields", fields}};
        if(sourceDirty) {
            action["source_text"]=source->toPlainText();
            action["text"]=selected.value("text");
            action["selection_outlines"]=outlines;
        }
        if (textDirty) { action["text"] = text->toHtml(); action["plain_text"] = text->toPlainText(); action["previous_plain_text"] = selectedPlain; action["selection_outlines"] = outlines; }
        return send(action) && commitStory();
    }
    QJsonObject pollDetection() {
        if(!state.value("busy").toBool()) return {};
        const QJsonObject action{{"action","poll"},{"can_apply",!pending()}};
        send(action);
        if(closeWhenIdle && !state.value("busy").toBool()) {
            closeWhenIdle=false;
            close();
        }
        return action;
    }
    bool format(const QJsonObject &change) {
        if(loading || selectedId.isEmpty()) return false;
        const auto before=text->textCursor();
        QJsonValue selection=QJsonValue::Null;
        if(before.hasSelection()) selection=QJsonArray{before.selectionStart(),before.selectionEnd()};
        if(pending() && !commit()) return false;
        if(!send({{"action","format"},{"id",selectedId},{"changes",QJsonArray{change}},{"selection_utf16",selection}})) return false;
        auto cursor=text->textCursor();
        const auto kind=change.value("kind").toString();
        if(kind=="alignment" || kind=="line_spacing" || kind=="direction" || kind=="outline" || kind=="outline_color" || kind=="outline_width" || kind=="font_manual") {
            const int end=std::max(0,text->document()->characterCount()-1);
            cursor.setPosition(std::clamp(before.anchor(),0,end));
            cursor.setPosition(std::clamp(before.position(),0,end),QTextCursor::KeepAnchor);
        } else cursor.movePosition(QTextCursor::End);
        text->setTextCursor(cursor);
        return true;
    }
    QJsonObject letteringStyle() const {
        const auto format=text->textCursor().charFormat();
        auto font=family->currentFont();
        if(font.family().isEmpty()) font=QApplication::font();
        return {{"font_family",font.family()},{"font_size",pointSize->value()},
            {"line_spacing",spacing->value()},{"alignment",alignment->currentData().toInt()},
            {"direction",direction->currentData().toInt()},
            {"text_color",selected.value("text_color").toString("#ff000000")},
            {"bold",format.fontWeight()==QFont::Bold},{"italic",format.fontItalic()},
            {"underline",format.fontUnderline()},{"outline",outlineCheckbox->isChecked()},
            {"outline_color",outlineCheckbox->isChecked()?QJsonValue(outlineColorButton->property("selected_color").toString()):QJsonValue(QJsonValue::Null)},
            {"outline_width",outlineCheckbox->isChecked()?outlineWidth->value():0.0}};
    }
    void addText() {
        if(pages->count()==0 || (pending() && !commit())) return;
        const int pageWidth=state.value("width").toInt(), pageHeight=state.value("height").toInt();
        const int w=std::min(240,pageWidth), h=std::min(80,pageHeight);
        const auto center=view->mapToScene(view->viewport()->rect().center());
        const int px=std::clamp(int(center.x())-w/2,0,pageWidth-w), py=std::clamp(int(center.y())-h/2,0,pageHeight-h);
        const auto identity=QUuid::createUuid().toString(QUuid::Id128);
        QGraphicsTextItem initial;
        initial.setPlainText({});
        const auto origin=initial.boundingRect().center();
        auto font=family->currentFont();
        if(font.family().isEmpty()) font.setFamily(QFontInfo(QApplication::font()).family());
        const QJsonObject item{{"text",""},{"object_id",identity},{"font_family",font.family()},
            {"font_size",pointSize->value()},{"text_color",QString("#ff000000")},{"alignment",alignment->currentData().toInt()},
            {"line_spacing",spacing->value()},{"emotion","normal"},{"font_manual",false},
            {"outline_color",QJsonValue::Null},{"outline_width",1},{"outline",false},
            {"bold",false},{"italic",false},{"underline",false},{"direction",direction->currentData().toInt()},
            {"position",QJsonArray{px,py}},{"rotation",0},{"scale",1},{"z_value",1},
            {"transform_origin",QJsonArray{origin.x(),origin.y()}},{"width",w},{"height",QJsonValue::Null},
            {"vertical",false},{"layout_overflow",false},{"selection_outlines",QJsonArray{}}};
        if(send({{"action","add_text"},{"item",item},{"bounds",QJsonArray{px,py,px+w,py+h}}})) {
            if(auto *entry=object(identity)) objects->setCurrentItem(entry);
            text->setFocus();
        }
    }
    QJsonObject regionAt(int index) const {
        for(const auto &value:state.value("regions").toArray()) {
            const auto region=value.toObject();
            if(region.value("index").toInt(-1)==index) return region;
        }
        return {};
    }
    void selectRegion(int index) {
        if(loading || (pending() && !commit())) return;
        const auto region=regionAt(index);
        if(region.isEmpty()) return;
        for(const auto &value:state.value("text_region_links").toArray()) {
            const auto link=value.toObject();
            if(link.value("index").isDouble() && link.value("index").toInt()==index && link.value("error").isNull()) {
                if(auto *entry=object(link.value("id").toString())) {
                    if(objects->currentItem()==entry) select(link.value("id").toString());
                    else objects->setCurrentItem(entry);
                    return;
                }
            }
        }
        { QSignalBlocker blocker(objects); objects->setCurrentItem(nullptr); }
        select({});
        loading=true; selectedRegion=index; selectedRegionId=region.value("object_id");
        source->setPlainText(region.value("text").toString());
        text->document()->setDefaultFont(QApplication::font());
        text->setCurrentCharFormat(QTextCharFormat());
        text->setPlainText(region.value("translation").toString());
        const auto error=region.value("error").toString();
        source->setEnabled(error.isEmpty()); text->setEnabled(error.isEmpty()); apply->setEnabled(error.isEmpty());
        source->setToolTip(error); text->setToolTip(error);
        inputDirection();
        loading=false;
    }
    void select(const QString &id) {
        if (loading || (pending() && id==selectedId)) return;
        if (pending() && id != selectedId && !commit()) {
            QSignalBlocker blocker(objects); objects->setCurrentItem(object(selectedId)); return;
        }
        selectedId = id; selected = {}; selectedRegion=-1; selectedRegionId=QJsonValue::Null;
        for (const auto &value : state.value("items").toArray()) {
            const auto item = value.toObject();
            if (item.value("object_id").toString() == id) { selected = item; break; }
        }
        loading = true;
        const auto position = selected.value("position").toArray();
        x->setValue(position.size() == 2 ? position[0].toDouble() : 0);
        y->setValue(position.size() == 2 ? position[1].toDouble() : 0);
        width->setValue(selected.value("width").toDouble(100));
        rotation->setValue(selected.value("rotation").toDouble());
        const auto content = selected.value("text").toString();
        static const QRegularExpression html("<(div|span|p|br|html|body|style)[^>]*>", QRegularExpression::CaseInsensitiveOption);
        if (html.match(content).hasMatch()) text->setHtml(content);
        else {
            text->setPlainText(content);
            QTextCursor cursor(text->document()); cursor.select(QTextCursor::Document);
            QFont font(selected.value("font_family").toString());
            font.setPointSizeF(selected.value("font_size").toDouble(20));
            font.setBold(selected.value("bold").toBool()); font.setItalic(selected.value("italic").toBool()); font.setUnderline(selected.value("underline").toBool());
            QTextCharFormat format; format.setFont(font); format.setForeground(QColor(selected.value("text_color").toString("#000000")));
            cursor.mergeCharFormat(format);
            QTextBlockFormat block; block.setAlignment(Qt::Alignment(selected.value("alignment").toInt(Qt::AlignCenter)));
            block.setLineHeight(selected.value("line_spacing").toDouble(1.2) * 100, QTextBlockFormat::ProportionalHeight); cursor.mergeBlockFormat(block);
        }
        text->document()->setUndoRedoEnabled(false);
        selectedPlain = text->toPlainText();
        outlines = selected.value("selection_outlines").toArray(); textDirty = false; sourceDirty=false; changedGeometry.clear();
        source->clear(); source->setEnabled(false); source->setToolTip("No canonical source region / ไม่มีพื้นที่ต้นฉบับ"); text->setToolTip({});
        for(const auto &value:state.value("text_region_links").toArray()) {
            const auto link=value.toObject();
            if(link.value("id").toString()!=id) continue;
            const auto error=link.value("error").toString();
            if(!error.isEmpty()) { source->setToolTip(error); break; }
            if(!link.value("index").isDouble()) break;
            const int index=link.value("index").toInt(-1);
            const auto region=regionAt(index);
            if(region.isEmpty()) break;
            selectedRegion=index; selectedRegionId=region.value("object_id");
            source->setPlainText(region.value("text").toString()); source->setEnabled(true); source->setToolTip({});
            break;
        }
        family->setCurrentFont(QFont(selected.value("font_family").toString()));
        pointSize->setValue(selected.value("font_size").toDouble(20));
        spacing->setValue(selected.value("line_spacing").toDouble(1.2));
        alignment->setCurrentIndex(alignment->findData(selected.value("alignment").toInt(4)));
        direction->setCurrentIndex(direction->findData(selected.value("direction").toInt(0)));
        bool outlineVal = selected.value("outline").toBool();
        QString outlineColorStr = selected.value("outline_color").toString("#ffffff");
        double outlineWidthVal = selected.value("outline_width").toDouble(1.0);
        for (const auto &ov : outlines) {
            const auto o = ov.toObject();
            if (o.value("type").toString() == "full_document" || (o.value("start").toInt() == 0 && o.value("end").toInt() >= text->document()->characterCount() - 1)) {
                outlineVal = true;
                if (o.contains("color")) outlineColorStr = o.value("color").toString();
                if (o.contains("width")) outlineWidthVal = o.value("width").toDouble(outlineWidthVal);
            }
        }
        if (!QColor(outlineColorStr).isValid()) outlineColorStr = "#ffffff";
        outlineCheckbox->setChecked(!id.isEmpty() && outlineVal);
        outlineColorButton->setStyleSheet(QString("background-color: %1; border: 1px solid #888888; border-radius: 4px;").arg(outlineColorStr));
        outlineColorButton->setProperty("selected_color", outlineColorStr);
        outlineWidth->setValue(outlineWidthVal);

        QString emotionKey = selected.value("emotion").toString("normal").toLower().trimmed();
        QString emotionLabel = QString::fromUtf8("บทพูดปกติ");
        if (emotionKey == "soft" || emotionKey == "whisper") emotionLabel = QString::fromUtf8("เสียงเบา");
        else if (emotionKey == "thought" || emotionKey == "narration") emotionLabel = QString::fromUtf8("ความคิดและคำบรรยาย");
        else if (emotionKey == "shout") emotionLabel = QString::fromUtf8("ตะโกน");

        const bool manual = selected.value("font_manual").toBool();
        if (!id.isEmpty() && manual) {
            emotionStatus->setText(QString::fromUtf8("รูปแบบ: %1 (เลือกฟอนต์เอง)").arg(emotionLabel));
            fontAutoButton->setEnabled(true);
        } else {
            emotionStatus->setText(QString::fromUtf8("รูปแบบ: %1").arg(emotionLabel));
            fontAutoButton->setEnabled(false);
        }

        text->setEnabled(!id.isEmpty()); apply->setEnabled(!id.isEmpty());
        removeTextAction->setEnabled(!id.isEmpty());
        typographyControls->setEnabled(!id.isEmpty());
        for(auto *control:{x,y,width,rotation}) control->setEnabled(!id.isEmpty());
        correctionAvailability();
        inputDirection();
        loading = false;
    }
    Editor(MoxzkEditorCallback cb, void *ctx, const QString &settingsPath) : callback(cb), context(ctx) {
        translationSettings=new TranslationSettings(settingsPath,this);
        setWindowTitle(QString::fromUtf8("Moxzk native editor / แก้ไขข้อความ")); resize(1280, 850);
        auto *shell=new QWidget; auto *shellLayout=new QVBoxLayout(shell);
        shellLayout->setContentsMargins(0,0,0,0);
        auto *title=new QWidget; title->setObjectName("editorTitle");
        auto *titleLayout=new QHBoxLayout(title);
        titleLayout->addWidget(new QLabel(windowTitle())); titleLayout->addStretch();
        shellLayout->addWidget(title);
        auto *body=new QHBoxLayout; shellLayout->addLayout(body,1);
        auto *rail=new QWidget; rail->setObjectName("navigationRail"); rail->setFixedWidth(64);
        auto *railLayout=new QVBoxLayout(rail); body->addWidget(rail);
        auto *workspace=new QWidget; workspace->setObjectName("workspace");
        auto *workspaceLayout=new QVBoxLayout(workspace); body->addWidget(workspace,1);
        auto railButton=[&](QAction *a,const QString &label,QStyle::StandardPixmap icon) -> QToolButton * {
            auto *button=new QToolButton; button->setDefaultAction(a); button->setText(label);
            button->setToolTip(label+"\n"+a->text()); button->setAccessibleName(a->text()); button->setIcon(style()->standardIcon(icon));
            button->setToolButtonStyle(Qt::ToolButtonIconOnly); button->setIconSize(QSize(24,24)); button->setMinimumHeight(44);
            button->setSizePolicy(QSizePolicy::Expanding,QSizePolicy::Fixed); railLayout->addWidget(button);
            return button;
        };
        auto action = [&](const QString &label, const QKeySequence &shortcut, std::function<void()> fn) {
            auto *a = new QAction(label,this); addAction(a); a->setShortcut(shortcut); connect(a, &QAction::triggered, this, fn); return a;
        };
        auto *newAction=action("New from images / สร้างจากภาพ", QKeySequence::New, [this]() {
            const auto sources=QFileDialog::getOpenFileNames(this,"Import pages",{},"Images (*.png *.jpg *.jpeg *.webp)");
            if(sources.isEmpty())return;
            if((state.value("dirty").toBool() || pending()) && QMessageBox::question(this,"Unsaved changes","Discard changes and create another project?",QMessageBox::Yes|QMessageBox::No)!=QMessageBox::Yes)return;
            const auto destination=QFileDialog::getSaveFileName(this,"New project",{},"Moxzk (*.mxpr)");
            if(destination.isEmpty())return;
            QJsonArray inputs;for(const auto &source:sources)inputs.append(source);
            if(send({{"action","import"},{"path",destination},{"images",inputs}})) {
                for(int i=0;i<pages->count();++i)pages->item(i)->setCheckState(Qt::Unchecked);
                view->fitInView(scene->sceneRect(),Qt::KeepAspectRatio);
            }
        });
        auto *openAction=action("Open / เปิด", QKeySequence::Open, [this]() {
            const auto path = QFileDialog::getOpenFileName(this, "Open project", {}, "Moxzk (*.mxpr)");
            if (!path.isEmpty()) {
                if((state.value("dirty").toBool()||pending()) && QMessageBox::question(this,"Unsaved changes","Open another project without saving a copy?",QMessageBox::Yes|QMessageBox::No)!=QMessageBox::Yes) return;
                if(send({{"action","open"},{"path",path}})) {
                    for(int i=0;i<pages->count();++i) pages->item(i)->setCheckState(Qt::Unchecked);
                    view->fitInView(scene->sceneRect(),Qt::KeepAspectRatio);
                }
            }
        });
        auto *saveAction=action("Save copy / บันทึกสำเนา", QKeySequence::SaveAs, [this]() {
            if (pending() && !commit()) return;
            const auto path = QFileDialog::getSaveFileName(this, "Save project copy", {}, "Moxzk (*.mxpr)");
            if (!path.isEmpty()) send({{"action","save"},{"path",path}});
        });
        projectActions.append(saveAction);
        undoAction = action("Undo / ย้อนกลับ", QKeySequence::Undo, [this]() { if(pending()&&!commit()) return; send({{"action","undo"}}); });
        redoAction = action("Redo / ทำซ้ำ", QKeySequence::Redo, [this]() { if(pending()&&!commit()) return; send({{"action","redo"}}); });
        for(auto *a:{undoAction,redoAction}) { auto *button=new QToolButton; button->setDefaultAction(a); titleLayout->addWidget(button); }
        auto *processingToolbar=new QToolBar("Processing / ประมวลผล",workspace);
        processingToolbar->setObjectName("workspaceToolbar"); processingToolbar->setMovable(false);
        auto *workspaceHeader=new QWidget; workspaceHeader->setObjectName("workspaceHeader");
        auto *headerLayout=new QHBoxLayout(workspaceHeader); headerLayout->setContentsMargins(0,0,0,0);
        headerLayout->addWidget(processingToolbar,1);
        auto *modelLabel=new QLabel("AI Model"); headerLayout->addWidget(modelLabel);
        modelToolbar=new QComboBox; modelToolbar->setObjectName("modelToolbar");
        modelToolbar->setMinimumWidth(170); modelToolbar->setMaximumWidth(260);
        modelToolbar->setToolTip("Model used for the next translation / โมเดลสำหรับแปลครั้งถัดไป");
        headerLayout->addWidget(modelToolbar); translationSettings->bindModelToolbar(modelToolbar);
        workspaceLayout->addWidget(workspaceHeader);
        progressBar=new QProgressBar(workspace);
        progressBar->setObjectName("workspaceProgressBar");
        progressBar->setVisible(false);
        progressBar->setTextVisible(false);
        progressBar->setMaximumHeight(4);
        workspaceLayout->addWidget(progressBar);
        detectAction=processingToolbar->addAction("Detect regions / ตรวจจับพื้นที่");
        detectAction->setToolTip(QString::fromUtf8("Detect regions from the original page image; preserve existing regions.\nตรวจจับจากภาพต้นฉบับ โดยเก็บพื้นที่เดิมไว้"));
        connect(detectAction,&QAction::triggered,this,[this]() {
            if(pending() && !commit()) return;
            const bool gpu = translationSettings && translationSettings->useGpuCheck ? translationSettings->useGpuCheck->isChecked() : true;
            if(pages->count()>0 && !state.value("busy").toBool()) send({{"action","detect"},{"use_gpu",gpu}});
        });
        ocrEngine=new QComboBox(this);
        ocrEngine->setAccessibleName(QString::fromUtf8("OCR engine / เครื่องมืออ่านข้อความ"));
        ocrEngine->setToolTip(QString::fromUtf8("Choose the OCR model and language before reading source text.\nเลือกโมเดลและภาษาก่อนอ่านข้อความต้นฉบับ"));
        ocrEngine->addItem("Manga OCR (Japanese)","manga");
        ocrEngine->addItem("Paddle OCR — English","paddle-en");
        ocrEngine->addItem("Paddle OCR — Japanese","paddle-ja");
        ocrEngine->addItem("Paddle OCR — Chinese","paddle-ch");
        ocrEngine->addItem("Paddle OCR — Korean","paddle-ko");
        ocrEngine->addItem("Paddle OCR — Latin","paddle-latin");
        ocrEngine->addItem("Paddle OCR — Russian","paddle-ru");
        ocrEngine->addItem("Windows OneOCR / Snipping Tool","oneocr");
        ocrAction=processingToolbar->addAction("Recognize / อ่านข้อความ");
        ocrAction->setToolTip(QString::fromUtf8("Fill only regions with empty source text; preserve existing source and translations.\nเติมเฉพาะพื้นที่ที่ต้นฉบับว่าง โดยเก็บต้นฉบับและคำแปลเดิม"));
        connect(ocrAction,&QAction::triggered,this,[this]() {
            if(pending() && !commit()) return;
            if(pages->count()>0 && !state.value("regions").toArray().isEmpty() && !state.value("busy").toBool())
                send({{"action","ocr"},{"engine",ocrEngine->currentData().toString()}});
        });
        cancelAction=processingToolbar->addAction("Cancel / ยกเลิก");
        translateAction=new QAction("Translate / แปล",this);
        processingToolbar->insertAction(cancelAction,translateAction);
        connect(translateAction,&QAction::triggered,this,[this]() {
            if(pending() && !commit()) return;
            if(state.value("busy").toBool()) return;
            QDialog dialog(this); dialog.setWindowTitle("Translate / แปล");
            auto *layout=new QVBoxLayout(&dialog); auto *form=new QFormLayout; layout->addLayout(form);
            auto *summary=new QLabel(translationSettings->provider->currentText());
            summary->setTextFormat(Qt::PlainText); form->addRow("Provider / ผู้ให้บริการ",summary);
            auto *hint=new QLabel("Configure provider, model and keys in Settings / ตั้งค่าผู้ให้บริการ โมเดล และคีย์ใน Settings");
            hint->setWordWrap(true); form->addRow(hint);
            auto *selection=new QCheckBox("Selected region only / เฉพาะพื้นที่ที่เลือก"); selection->setEnabled(selectedRegion>=0); form->addRow(selection);
            auto *force=new QCheckBox("Retranslate / แปลใหม่"); form->addRow(force);
            auto *replace=new QCheckBox("Replace manually edited translations / แทนที่คำแปลที่แก้เอง"); replace->setEnabled(false); form->addRow(replace);
            connect(force,&QCheckBox::toggled,replace,[replace](bool enabled) {replace->setEnabled(enabled);if(!enabled)replace->setChecked(false);});
            auto *allPages=new QCheckBox("Run all pages (Batch) / ประมวลผลแปลทั้งเรื่อง"); form->addRow(allPages);
            connect(allPages,&QCheckBox::toggled,selection,[selection,this](bool all) {if(all)selection->setChecked(false);selection->setEnabled(!all && selectedRegion>=0);});
            auto *buttons=new QDialogButtonBox(QDialogButtonBox::Ok|QDialogButtonBox::Cancel); layout->addWidget(buttons);
            connect(buttons,&QDialogButtonBox::accepted,&dialog,&QDialog::accept);connect(buttons,&QDialogButtonBox::rejected,&dialog,&QDialog::reject);
            if(dialog.exec()!=QDialog::Accepted) return;
            auto options=translationSettings->options();
            options.insert("force_retranslate",force->isChecked()); options.insert("replace_manual",replace->isChecked());
            if(selection->isChecked()) options.insert("selected_ids",QJsonArray{QString("block-%1").arg(selectedRegion)});
            if(allPages->isChecked()) {
                const bool gpu = translationSettings && translationSettings->useGpuCheck ? translationSettings->useGpuCheck->isChecked() : true;
                send({
                    {"action","start_batch"},
                    {"ocr_engine",ocrEngine->currentData().toString()},
                    {"cleaner_engine",cleaner->currentData().toString()},
                    {"use_gpu",gpu},
                    {"config",translationSettings->config()},
                    {"options",options},
                    {"render_style",letteringStyle()}
                });
            } else {
                send({{"action","translate"},{"config",translationSettings->config()},{"options",options}});
            }
        });
        cancelAction->setToolTip(QString::fromUtf8("Request cancellation and wait for the worker to finish.\nขอยกเลิกและรอให้งานประมวลผลสิ้นสุด"));
        connect(cancelAction,&QAction::triggered,this,[this]() {
            if(pending() && !commit()) return;
            if(state.value("busy").toBool()) send({{"action","cancel"}});
        });
        cleaner=new QComboBox(this);
        cleaner->setAccessibleName(QString::fromUtf8("Cleaner / เครื่องมือลบต้นฉบับ"));
        cleaner->addItem("LaMa","lama"); cleaner->addItem("AOT","aot");
        cleanAction=new QAction("Clean translated / ลบต้นฉบับ",this);
        processingToolbar->insertAction(cancelAction,cleanAction);
        const auto cleanHelp=QString::fromUtf8("Clean only regions with source text and a renderable translation; retain existing text and manual data.\nลบเฉพาะพื้นที่ที่มีต้นฉบับและคำแปลที่แสดงผลได้ โดยเก็บข้อความและข้อมูลที่แก้เองไว้");
        cleaner->setToolTip(cleanHelp); cleanAction->setToolTip(cleanHelp);
        connect(cleanAction,&QAction::triggered,this,[this]() {
            if(pending() && !commit()) return;
            const bool gpu = translationSettings && translationSettings->useGpuCheck ? translationSettings->useGpuCheck->isChecked() : true;
            if(pages->count()>0 && !state.value("regions").toArray().isEmpty() && !state.value("busy").toBool())
                send({{"action","clean"},{"engine",cleaner->currentData().toString()},{"use_gpu",gpu}});
        });
        runAllAction=action("Run All / รันทั้งหมด",QKeySequence("Ctrl+Shift+B"),[this](){
            if(pending() && !commit()) return;
            if(pages->count()>0 && !state.value("busy").toBool()) {
                const bool gpu = translationSettings && translationSettings->useGpuCheck ? translationSettings->useGpuCheck->isChecked() : true;
                send({
                    {"action","start_batch"},
                    {"ocr_engine",ocrEngine->currentData().toString()},
                    {"cleaner_engine",cleaner->currentData().toString()},
                    {"use_gpu",gpu},
                    {"config",translationSettings->config()},
                    {"options",translationSettings->options()},
                    {"render_style",letteringStyle()}
                });
            }
        });
        runAllAction->setToolTip(QString::fromUtf8("Batch translate all pages: Detect -> OCR -> Translate -> Clean -> Render.\nประมวลผลแปลทั้งเรื่องอัตโนมัติ"));
        projectActions.append(runAllAction);
        addTextAction=action("Add text / เพิ่มข้อความ",QKeySequence("Ctrl+Shift+T"),[this](){addText();});
        projectActions.append(addTextAction);
        removeTextAction=action("Delete text / ลบข้อความ",QKeySequence("Ctrl+Shift+Delete"),[this](){
            if(selectedId.isEmpty() || (pending() && !commit())) return;
            send({{"action","remove_text"},{"id",selectedId},{"previous_plain_text",selectedPlain}});
        });
        auto *exportImageAction=action("Export image", {}, [this]() {
            if (pending() && !commit()) return;
            const auto path = QFileDialog::getSaveFileName(this,"Export current page",{},"Images (*.png *.jpg *.webp)");
            if (!path.isEmpty()) send({{"action","export_image"},{"path",path}});
        });
        projectActions.append(exportImageAction);
        auto *exportZipAction=action("Export checked ZIP", {}, [this]() {
            if (pending() && !commit()) return; QJsonArray selection;
            for (int i=0; i<pages->count(); ++i) if (pages->item(i)->checkState()==Qt::Checked) selection.append(i);
            if (selection.isEmpty()) {
                QMessageBox::information(this, "Export checked ZIP", "Please check at least one page to export. / กรุณาเลือกอย่างน้อยหนึ่งหน้าเพื่อส่งออก");
                return;
            }
            const auto path = QFileDialog::getSaveFileName(this,"Export checked pages",{},"ZIP (*.zip)");
            if (!path.isEmpty()) {
                send({{"action","export_zip"},{"path",path},{"pages",selection}});
                if (exportProgressDialog) {
                    delete exportProgressDialog;
                    exportProgressDialog = nullptr;
                }
            }
        });
        projectActions.append(exportZipAction);
        exportZipAction->setToolTip(QString::fromUtf8("Export checked pages whose final image differs from the original.\nส่งออกเฉพาะหน้าที่เลือกและมีภาพเปลี่ยนจากต้นฉบับ"));
        railButton(newAction,"New from images",QStyle::SP_FileIcon);
        railButton(openAction,"Open",QStyle::SP_DialogOpenButton);
        railButton(saveAction,"Save copy",QStyle::SP_DialogSaveButton);
        railButton(exportImageAction,"Export image",QStyle::SP_ArrowForward);
        railButton(exportZipAction,"Export checked ZIP",QStyle::SP_DirIcon);
        auto *railDivider=new QFrame;
        railDivider->setFrameShape(QFrame::HLine);
        railDivider->setFrameShadow(QFrame::Sunken);
        railLayout->addWidget(railDivider);
        searchRailAction=action("Search / ค้นหา", QKeySequence::Find, [this]() {
            if(tabs) tabs->setCurrentIndex(tabs->currentIndex()==2 ? 0 : 2);
        });
        searchRailBtn=railButton(searchRailAction,"Search",QStyle::SP_FileDialogContentsView);
        searchRailBtn->setCheckable(true);
        settingsDialog=new QDialog(this); settingsDialog->setWindowTitle("Settings / การตั้งค่า");
        settingsDialog->resize(720,480); settingsDialog->setModal(true);
        auto *settingsLayout=new QVBoxLayout(settingsDialog);
        settingsLayout->addWidget(new QLabel("Settings / การตั้งค่า"));
        if(!translationSettings->loadWarning.isEmpty()) {
            auto *warning=new QLabel(translationSettings->loadWarning); warning->setTextFormat(Qt::PlainText);
            warning->setWordWrap(true); settingsLayout->addWidget(warning);
        }
        auto *settingsBody=new QHBoxLayout; settingsLayout->addLayout(settingsBody,1);
        auto *categories=new QListWidget; categories->addItems({"Tools / เครื่องมือ","LLMs / โมเดลภาษา","Credentials / คีย์","General / ทั่วไป","Save & Export / บันทึกและส่งออก","Shortcuts / คีย์ลัด"}); categories->setCurrentRow(0);
        categories->setObjectName("settingsCategories");
        categories->setFixedWidth(160); settingsBody->addWidget(categories);
        auto *settingsContent=new QWidget; settingsContent->setObjectName("settingsToolsContent");
        auto *settingsForm=new QFormLayout(settingsContent);
        restoreProcessingTools(ocrEngine,cleaner,translationSettings->store());
        settingsForm->addRow(new QLabel("Tools / เครื่องมือ"));
        settingsForm->addRow("Text recognition / OCR",ocrEngine);
        settingsForm->addRow("Image cleaning / ลบต้นฉบับ",cleaner);
        settingsForm->addRow("Translator / ผู้แปล",translationSettings->provider);
        settingsForm->addRow("Text detector / ตรวจจับข้อความ",translationSettings->detectorCombo);
        settingsForm->addRow("Use GPU / ใช้ GPU",translationSettings->useGpuCheck);
        settingsForm->addRow("HD strategy / กลยุทธ์ HD",translationSettings->hdStrategyCombo);
        settingsForm->addRow("Resize limit / ขนาดปรับลด",translationSettings->resizeLimitSpin);
        settingsForm->addRow("Crop margin / ขอบตัด",translationSettings->cropMarginSpin);
        settingsForm->addRow("Crop trigger size / ขนาดเริ่มตัด",translationSettings->cropTriggerSpin);
        auto *settingsPages=new QStackedWidget;
        for(auto *page:{settingsContent,translationSettings->llmPage,translationSettings->credentialsPage,translationSettings->generalPage,translationSettings->saveExportPage,translationSettings->shortcutsPage}) {
            auto *scroll=new QScrollArea; scroll->setWidgetResizable(true);
            scroll->setHorizontalScrollBarPolicy(Qt::ScrollBarAlwaysOff); scroll->setWidget(page); settingsPages->addWidget(scroll);
        }
        settingsBody->addWidget(settingsPages,1);
        connect(categories,&QListWidget::currentRowChanged,settingsPages,&QStackedWidget::setCurrentIndex);
        auto *settingsClose=new QDialogButtonBox(QDialogButtonBox::Save|QDialogButtonBox::Close);
        settingsClose->button(QDialogButtonBox::Save)->setObjectName("settingsSave");
        connect(settingsClose->button(QDialogButtonBox::Save),&QPushButton::clicked,settingsDialog,[this]() {
            try {
                saveProcessingTools(ocrEngine,cleaner,translationSettings->store());
                translationSettings->save();
                statusBar()->showMessage("Settings saved / บันทึกการตั้งค่าแล้ว");
            }
            catch(const std::exception &) { QMessageBox::warning(settingsDialog,"Settings / การตั้งค่า","Could not save settings or credentials. Please retry. / บันทึกการตั้งค่าหรือคีย์ไม่สำเร็จ กรุณาลองใหม่"); }
        });
        connect(settingsClose,&QDialogButtonBox::rejected,settingsDialog,&QDialog::reject);
        settingsLayout->addWidget(settingsClose);
        settingsAction=action("Settings / การตั้งค่า",{},[this]() {
            settingsDialog->move(mapToGlobal(rect().center())-settingsDialog->rect().center());
            settingsDialog->exec();
        });
        railButton(settingsAction,"Settings",QStyle::SP_FileDialogDetailedView); railLayout->addStretch();
        auto *split = new QSplitter;
        split->setObjectName("workspaceSplitter");
        pages = new QListWidget; pages->setMaximumWidth(220); split->addWidget(pages);
        scene = new QGraphicsScene(this); auto *cv = new CanvasView(scene); cv->editor = this; view = cv; view->setDragMode(QGraphicsView::RubberBandDrag); split->addWidget(view);
        tabs=new QTabWidget; tabs->setObjectName("workspaceRightTabs"); tabs->setMinimumWidth(320);
        auto *panel = new QWidget; auto *panelLayout=new QVBoxLayout(panel);
        auto *addButton=new QToolButton; addButton->setDefaultAction(addTextAction); panelLayout->addWidget(addButton);
        auto *toolsBody=new QWidget; auto *toolsLayout=new QVBoxLayout(toolsBody);
        auto *textCard=new QGroupBox; textCard->setObjectName("textTranslationCard"); auto *textLayout=new QVBoxLayout(textCard);
        auto *textHeader=new QHBoxLayout; textLayout->addLayout(textHeader);
        textHeader->addWidget(new QLabel("Text & Translation")); textHeader->addStretch();
        allLanguages=new QPushButton(QString::fromUtf8("Set for all / ทุกหน้า")); allLanguages->setFocusPolicy(Qt::NoFocus);
        allLanguages->setToolTip(QString::fromUtf8("Apply this page's source and target languages to all pages.\nใช้ภาษาต้นฉบับและปลายทางของหน้านี้กับทุกหน้า")); textHeader->addWidget(allLanguages);
        auto *languageRow=new QHBoxLayout; textLayout->addLayout(languageRow);
        sourceLanguage=new QComboBox; targetLanguage=new QComboBox;
        sourceLanguage->setObjectName("pageSourceLanguage"); targetLanguage->setObjectName("pageTargetLanguage");
        const QStringList sources{"Auto","Korean","Japanese","French","Chinese","English","Russian","German","Dutch","Spanish","Italian"};
        const QStringList targets{"English","Korean","Japanese","French","Simplified Chinese","Traditional Chinese","Russian","German","Dutch","Spanish","Italian","Turkish","Polish","Portuguese","Brazilian Portuguese","Thai","Vietnamese","Hungarian","Indonesian","Finnish","Arabic","Hebrew","Czech","Croatian","Persian","Romanian","Mongolian"};
        for(const auto &language:sources) sourceLanguage->addItem(language,language);
        for(const auto &language:targets) targetLanguage->addItem(language=="Thai" ? QString::fromUtf8("Thai / ไทย") : language,language);
        sourceLanguage->setAccessibleName(QString::fromUtf8("Source language / ภาษาต้นฉบับ")); targetLanguage->setAccessibleName(QString::fromUtf8("Target language / ภาษาปลายทาง"));
        sourceLanguage->setToolTip(sourceLanguage->accessibleName()); targetLanguage->setToolTip(targetLanguage->accessibleName());
        for(auto *combo:{sourceLanguage,targetLanguage}) { combo->setSizeAdjustPolicy(QComboBox::AdjustToMinimumContentsLengthWithIcon); combo->setMinimumContentsLength(4); }
        languageRow->addWidget(sourceLanguage,1); languageRow->addWidget(new QLabel(QString::fromUtf8("→"))); languageRow->addWidget(targetLanguage,1);
        connect(sourceLanguage,&QComboBox::activated,this,[this](int) { changeLanguages(false); });
        connect(targetLanguage,&QComboBox::activated,this,[this](int) { changeLanguages(false); });
        connect(allLanguages,&QPushButton::clicked,this,[this]() { changeLanguages(true); });
        auto *editors=new QHBoxLayout; textLayout->addLayout(editors);
        source=new ComposingTextEdit; source->setAcceptRichText(false);
        text=new ComposingTextEdit;
        for(const auto &pair:QList<QPair<QString,ComposingTextEdit *>>{{"Source / ต้นฉบับ",source},{"Translation / คำแปล",text}}) {
            auto *column=new QVBoxLayout; editors->addLayout(column,1);
            column->addWidget(new QLabel(pair.first)); pair.second->setAccessibleName(pair.first);
            pair.second->setFixedHeight(105); pair.second->setMinimumWidth(60); column->addWidget(pair.second);
        }
        source->document()->setUndoRedoEnabled(false);
        toolsLayout->addWidget(textCard);
        auto *typography=new QGroupBox("Typography"); typographyControls=typography; auto *form = new QFormLayout(typography);
        form->setRowWrapPolicy(QFormLayout::WrapLongRows);
        form->setFieldGrowthPolicy(QFormLayout::AllNonFixedFieldsGrow);

        auto *fontRow = new QHBoxLayout;
        family=new QFontComboBox; family->setSizeAdjustPolicy(QComboBox::AdjustToMinimumContentsLengthWithIcon); family->setMinimumContentsLength(10);
        family->setToolTip("Font / ฟอนต์"); fontRow->addWidget(family,1);
        fontImportBtn=new QToolButton; fontImportBtn->setText("...");
        fontImportBtn->setToolTip(QString::fromUtf8("Import Font (*.ttf, *.otf)\nนำเข้าฟอนต์"));
        fontImportBtn->setIcon(style()->standardIcon(QStyle::SP_DialogOpenButton));
        connect(fontImportBtn,&QToolButton::clicked,this,[this](){
            const QString path=QFileDialog::getOpenFileName(this,QString::fromUtf8("Import Font / นำเข้าฟอนต์"),QString(),"Fonts (*.ttf *.otf *.woff *.woff2 *.ttc)");
            if(!path.isEmpty()){
                const int fontId=QFontDatabase::addApplicationFont(path);
                if(fontId!=-1){
                    const QStringList families=QFontDatabase::applicationFontFamilies(fontId);
                    if(!families.isEmpty()){
                        const QString imported=families.first();
                        family->setCurrentFont(QFont(imported));
                        if(!selectedId.isEmpty()){
                            format({{"kind","font"},{"family",imported},{"size",pointSize->value()}});
                        }
                    }
                }
            }
        });
        fontRow->addWidget(fontImportBtn);
        pointSize=new QDoubleSpinBox; pointSize->setRange(1,1000); pointSize->setDecimals(2); pointSize->setValue(20); pointSize->setFixedWidth(84);
        pointSize->setToolTip("Font Size / ขนาดตัวอักษร"); fontRow->addWidget(pointSize);
        form->addRow("Font / ฟอนต์",fontRow);

        auto *formatBar = new QWidget; auto *formatLayout = new QHBoxLayout(formatBar);
        formatLayout->setContentsMargins(0,0,0,0); formatLayout->setSpacing(4);
        auto *color=new QPushButton("Color / สี"); color->setToolTip("Font Color / สีตัวอักษร"); formatLayout->addWidget(color);
        alignment=new QComboBox; alignment->addItem("Left / ซ้าย",1); alignment->addItem("Center / กลาง",4); alignment->addItem("Right / ขวา",2); formatLayout->addWidget(alignment);
        direction=new QComboBox; direction->addItem("LTR",0); direction->addItem("RTL",1); direction->addItem("Auto",2); direction->setToolTip("Text direction / ทิศทางข้อความ"); formatLayout->addWidget(direction);
        for (int i=0;i<3;++i) {
            auto *button = new QPushButton(QStringList{"B","I","U"}[i]); button->setMaximumWidth(28); formatLayout->addWidget(button);
            connect(button,&QPushButton::clicked,this,[this,i]() {
                const auto existing=text->textCursor().charFormat();
                const bool value=i==0 ? existing.fontWeight()!=QFont::Bold : (i==1 ? !existing.fontItalic() : !existing.fontUnderline());
                format({{"kind",QStringList{"bold","italic","underline"}[i]},{"value",value}});
            });
        }
        form->addRow(formatBar);

        auto *outlineRow = new QHBoxLayout; outlineRow->setSpacing(4);
        outlineCheckbox = new QCheckBox("Outline / เส้นขอบ"); outlineCheckbox->setToolTip("Enable outline / เปิดใช้เส้นขอบ"); outlineRow->addWidget(outlineCheckbox);
        outlineColorButton = new QPushButton; outlineColorButton->setToolTip("Outline Color / สีเส้นขอบ"); outlineColorButton->setFixedSize(26,26);
        outlineColorButton->setStyleSheet("background-color: #ffffff; border: 1px solid #888888; border-radius: 4px;"); outlineColorButton->setProperty("selected_color","#ffffff"); outlineRow->addWidget(outlineColorButton);
        outlineWidth = new QDoubleSpinBox; outlineWidth->setRange(0.0,100.0); outlineWidth->setSingleStep(0.05); outlineWidth->setDecimals(2); outlineWidth->setValue(1.0); outlineWidth->setFixedWidth(64);
        outlineWidth->setToolTip(QString::fromUtf8("Outline width: use arrows, type a value, or scroll\nความกว้างเส้นขอบ")); outlineRow->addWidget(outlineWidth);
        outlineRow->addStretch();
        auto *spacingLabel = new QLabel("Spacing / บรรทัด:"); spacingLabel->setToolTip(QString::fromUtf8("Line spacing: use arrows, type a value, or scroll\nระยะบรรทัด")); outlineRow->addWidget(spacingLabel);
        spacing = new QDoubleSpinBox; spacing->setRange(0.1,10.0); spacing->setSingleStep(0.1); spacing->setDecimals(2); spacing->setValue(1.2); spacing->setFixedWidth(64);
        spacing->setToolTip(spacingLabel->toolTip()); outlineRow->addWidget(spacing);
        form->addRow(outlineRow);

        auto *rotationRow = new QHBoxLayout;
        auto *rotationLabel = new QLabel("Rotation / หมุน:"); rotationRow->addWidget(rotationLabel);
        rotation = new QDoubleSpinBox; rotation->setRange(-360.0,360.0); rotation->setSingleStep(1.0); rotation->setDecimals(1); rotation->setSuffix(QString::fromUtf8("°")); rotation->setFixedWidth(100);
        rotation->setToolTip(QString::fromUtf8("Text rotation: type an angle, use arrows, or scroll; 0 resets it\nมุมหมุนข้อความ")); rotationRow->addWidget(rotation); rotationRow->addStretch();
        form->addRow(rotationRow);

        auto *emotionRow = new QHBoxLayout; emotionRow->setSpacing(6);
        emotionStatus = new QLabel(QString::fromUtf8("รูปแบบ: บทพูดปกติ")); emotionStatus->setObjectName("emotionStatusBadge"); emotionRow->addWidget(emotionStatus);
        fontAutoButton = new QPushButton(QString::fromUtf8("ใช้ฟอนต์อัตโนมัติ")); fontAutoButton->setToolTip(QString::fromUtf8("ยกเลิกการเลือกฟอนต์เองสำหรับกล่องข้อความที่เลือก")); fontAutoButton->setEnabled(false);
        emotionRow->addWidget(fontAutoButton); emotionRow->addStretch();
        form->addRow(emotionRow);
        toolsLayout->addWidget(typography);

        auto *boxCard=new QGroupBox("Box Drawing"); auto *boxForm=new QFormLayout(boxCard);
        boxForm->setRowWrapPolicy(QFormLayout::WrapLongRows);
        boxForm->setFieldGrowthPolicy(QFormLayout::AllNonFixedFieldsGrow);
        auto *boxToolsRow = new QHBoxLayout;
        auto *boxGroup = new QButtonGroup(this);
        boxGroup->setExclusive(true);
        box_button = new QToolButton; box_button->setCheckable(true); box_button->setChecked(true); box_button->setText("Select / เลือก");
        box_button->setToolTip(QString::fromUtf8("Draw or Select Text Boxes\nวาดหรือเลือกกล่องข้อความ"));
        box_button->setIcon(style()->standardIcon(QStyle::SP_FileDialogListView)); boxToolsRow->addWidget(box_button);
        pan_button = new QToolButton; pan_button->setCheckable(true); pan_button->setChecked(false); pan_button->setText("Pan / เลื่อนมุมมอง");
        pan_button->setToolTip(QString::fromUtf8("Pan Image\nเลื่อนมุมมองภาพ"));
        pan_button->setIcon(style()->standardIcon(QStyle::SP_ArrowRight)); boxToolsRow->addWidget(pan_button);
        boxGroup->addButton(box_button);
        boxGroup->addButton(pan_button);
        auto *removeButton=new QToolButton; removeButton->setDefaultAction(removeTextAction); boxToolsRow->addWidget(removeButton);
        boxToolsRow->addStretch();
        boxForm->addRow(boxToolsRow);
        connect(boxGroup,&QButtonGroup::buttonClicked,this,[this](QAbstractButton *btn){
            if(btn==pan_button) {
                view->setDragMode(QGraphicsView::ScrollHandDrag);
            } else {
                view->setDragMode(QGraphicsView::RubberBandDrag);
            }
        });

        auto boxSpin = [&](const QString &label,double min,double max) { auto *s = new QDoubleSpinBox; s->setRange(min,max); s->setDecimals(2); boxForm->addRow(label,s); return s; };
        x=boxSpin("X",-1000000,1000000); y=boxSpin("Y",-1000000,1000000); width=boxSpin("Width / ความกว้าง",1,1000000);
        toolsLayout->addWidget(boxCard);

        for(const auto &pair : QList<QPair<QString,QDoubleSpinBox *>>{{"x",x},{"y",y},{"width",width},{"rotation",rotation}}) {
            connect(pair.second,&QDoubleSpinBox::valueChanged,this,[this,key=pair.first](double){if(!loading && !selectedId.isEmpty()) changedGeometry.insert(key);});
        }
        connect(family,&QFontComboBox::currentFontChanged,this,[this](const QFont &font){if(!loading) format({{"kind","font"},{"family",font.family()},{"size",pointSize->value()}});});
        connect(pointSize,&QDoubleSpinBox::valueChanged,this,[this](double value){if(!loading) format({{"kind","size"},{"value",value}});});
        connect(spacing,&QDoubleSpinBox::valueChanged,this,[this](double value){if(!loading) format({{"kind","line_spacing"},{"value",value}});});
        connect(alignment,&QComboBox::activated,this,[this](int index){format({{"kind","alignment"},{"value",alignment->itemData(index).toInt()}});});
        connect(direction,&QComboBox::activated,this,[this](int index){format({{"kind","direction"},{"value",direction->itemData(index).toInt()}});});
        connect(color,&QPushButton::clicked,this,[this](){
            const auto chosen=QColorDialog::getColor(QColor(selected.value("text_color").toString()),this,"Text color",QColorDialog::ShowAlphaChannel);
            if(chosen.isValid()) format({{"kind","color"},{"value",chosen.name(QColor::HexArgb)}});
        });
        connect(outlineCheckbox,&QCheckBox::toggled,this,[this](bool checked){
            if(!loading && !selectedId.isEmpty()) format({{"kind","outline"},{"value",checked}});
        });
        connect(outlineColorButton,&QPushButton::clicked,this,[this](){
            if(loading || selectedId.isEmpty()) return;
            const auto current = outlineColorButton->property("selected_color").toString();
            const auto chosen = QColorDialog::getColor(QColor(current.isEmpty() ? "#ffffff" : current), this, "Outline color", QColorDialog::ShowAlphaChannel);
            if(chosen.isValid()) {
                outlineColorButton->setStyleSheet(QString("background-color: %1; border: 1px solid #888888; border-radius: 4px;").arg(chosen.name()));
                outlineColorButton->setProperty("selected_color", chosen.name(QColor::HexArgb));
                format({{"kind","outline_color"},{"value",chosen.name(QColor::HexArgb)}});
            }
        });
        connect(outlineWidth,&QDoubleSpinBox::valueChanged,this,[this](double value){
            if(!loading && !selectedId.isEmpty()) format({{"kind","outline_width"},{"value",value}});
        });
        connect(fontAutoButton,&QPushButton::clicked,this,[this](){
            if(loading || selectedId.isEmpty()) return;
            format({{"kind","font_manual"},{"value",false}});
            fontAutoButton->setEnabled(false);
            QString emotionKey = selected.value("emotion").toString("normal").toLower().trimmed();
            QString emotionLabel = QString::fromUtf8("บทพูดปกติ");
            if (emotionKey == "soft" || emotionKey == "whisper") emotionLabel = QString::fromUtf8("เสียงเบา");
            else if (emotionKey == "thought" || emotionKey == "narration") emotionLabel = QString::fromUtf8("ความคิดและคำบรรยาย");
            else if (emotionKey == "shout") emotionLabel = QString::fromUtf8("ตะโกน");
            emotionStatus->setText(QString::fromUtf8("รูปแบบ: %1").arg(emotionLabel));
        });
        auto *inpCard=new QGroupBox("Inpainting"); auto *inpForm=new QFormLayout(inpCard);
        inpForm->setRowWrapPolicy(QFormLayout::WrapLongRows);
        inpForm->setFieldGrowthPolicy(QFormLayout::AllNonFixedFieldsGrow);

        auto *inpToolsRow=new QHBoxLayout;
        auto *inpGroup=new QButtonGroup(this);
        inpGroup->setExclusive(true);
        brushButton=new QToolButton; brushButton->setCheckable(true); brushButton->setText("Brush / แปรง");
        brushButton->setToolTip(QString::fromUtf8("Draw Brush Strokes for Cleaning Image\nวาดรอยแปรงเพื่อลบภาพ"));
        brushButton->setIcon(style()->standardIcon(QStyle::SP_FileDialogContentsView));
        eraserButton=new QToolButton; eraserButton->setCheckable(true); eraserButton->setText("Eraser / ยางลบ");
        eraserButton->setToolTip(QString::fromUtf8("Erase Brush Strokes\nลบรอยแปรง"));
        eraserButton->setIcon(style()->standardIcon(QStyle::SP_DialogResetButton));
        repairButton=new QToolButton; repairButton->setCheckable(true); repairButton->setText("Repair / ซ่อมแซม");
        repairButton->setToolTip(QString::fromUtf8("Repair Brush (Alt+click to sample color)\nแปรงซ่อมแซมภาพ (Alt+คลิกเพื่อดูดสี)"));
        repairButton->setIcon(style()->standardIcon(QStyle::SP_BrowserReload));
        inpGroup->addButton(brushButton);
        inpGroup->addButton(eraserButton);
        inpGroup->addButton(repairButton);
        connect(inpGroup, &QButtonGroup::buttonClicked, this, [this](QAbstractButton *btn) {
            if (btn == brushButton) {
                currentDrawingTool = brushButton->isChecked() ? "brush" : "";
            } else if (btn == eraserButton) {
                currentDrawingTool = eraserButton->isChecked() ? "eraser" : "";
            } else if (btn == repairButton) {
                currentDrawingTool = repairButton->isChecked() ? "repair" : "";
            }
            if (!currentDrawingTool.isEmpty()) {
                view->setDragMode(QGraphicsView::NoDrag);
            } else {
                view->setDragMode(pan_button && pan_button->isChecked() ? QGraphicsView::ScrollHandDrag : QGraphicsView::RubberBandDrag);
            }
        });
        inpToolsRow->addWidget(brushButton);
        inpToolsRow->addWidget(eraserButton);
        inpToolsRow->addWidget(repairButton);
        inpToolsRow->addStretch();
        inpForm->addRow(inpToolsRow);

        auto *brushSizeRow=new QHBoxLayout;
        auto *brushSizeLabel=new QLabel("10 px"); brushSizeLabel->setFixedWidth(52); brushSizeLabel->setAlignment(Qt::AlignCenter);
        brushSlider=new QSlider(Qt::Horizontal); brushSlider->setRange(1,100); brushSlider->setValue(10);
        brushSlider->setToolTip(QString::fromUtf8("Brush/Eraser Size Slider\nขนาดรอยแปรง/ยางลบ"));
        connect(brushSlider,&QSlider::valueChanged,brushSizeLabel,[brushSizeLabel](int v){brushSizeLabel->setText(QString("%1 px").arg(v));});
        brushSizeRow->addWidget(brushSlider,1);
        brushSizeRow->addWidget(brushSizeLabel);
        inpForm->addRow("Brush size / ขนาดแปรง:",brushSizeRow);

        auto *inpActionRow=new QHBoxLayout;
        auto *cleanMaskBtn=new QPushButton("Clean Masked Area / ลบพื้นที่มาร์ก");
        cleanMaskBtn->setToolTip(QString::fromUtf8("Run image cleaning on the red mask\nลบภาพเฉพาะพื้นที่มาร์กสีแดง"));
        connect(cleanMaskBtn, &QPushButton::clicked, this, [this]() {
            if (cleanAction && cleanAction->isEnabled()) {
                cleanAction->trigger();
            }
        });
        auto *clearStrokesBtn=new QPushButton("Clear / ล้าง");
        clearStrokesBtn->setToolTip(QString::fromUtf8("Remove all the brush strokes on the Image\nลบรอยแปรงทั้งหมดบนภาพ"));
        connect(clearStrokesBtn, &QPushButton::clicked, this, [this]() {
            for (auto *item : strokeItems) {
                if (item) {
                    scene->removeItem(item);
                    delete item;
                }
            }
            strokeItems.clear();
        });
        inpActionRow->addWidget(cleanMaskBtn,1);
        inpActionRow->addWidget(clearStrokesBtn);
        inpForm->addRow(inpActionRow);
        toolsLayout->addWidget(inpCard);

        apply = new QPushButton("Apply / ใช้การแก้ไข"); toolsLayout->addWidget(apply); toolsLayout->addStretch();
        auto *toolsScroll=new QScrollArea; toolsScroll->setObjectName("workspaceToolsScroll");
        toolsScroll->setWidgetResizable(true); toolsScroll->setHorizontalScrollBarPolicy(Qt::ScrollBarAlwaysOff);
        toolsScroll->setWidget(toolsBody); panelLayout->addWidget(toolsScroll,1);
        tabs->addTab(panel,"Tools");

        auto *layersPanel=new QWidget;
        auto *layersLayout=new QVBoxLayout(layersPanel);
        layersLayout->setContentsMargins(4,4,4,4);
        layersLayout->setSpacing(4);
        auto *layersHeader=new QHBoxLayout;
        auto *layersRefresh=new QPushButton("Refresh / รีเฟรช");
        layersRefresh->setObjectName("textLayersRefresh");
        layersHeader->addStretch();
        layersHeader->addWidget(layersRefresh);
        layersLayout->addLayout(layersHeader);
        auto *layersHint=new QLabel(QString::fromUtf8("Drag text within its image to change which text appears on top.\nลากข้อความในภาพเพื่อสลับลำดับการแสดงผล"));
        layersHint->setWordWrap(true);
        layersLayout->addWidget(layersHint);
        objects=new QListWidget;
        objects->setObjectName("textLayersList");
        objects->setDragDropMode(QAbstractItemView::InternalMove);
        objects->setDefaultDropAction(Qt::MoveAction);
        objects->setDragEnabled(true);
        layersLayout->addWidget(objects,1);
        tabs->addTab(layersPanel,"Text layers");

        auto *searchPanel=new QWidget;
        searchPanel->setObjectName("workspaceSearchPanel");
        auto *searchLayout=new QVBoxLayout(searchPanel);
        searchLayout->setContentsMargins(6,6,6,6);
        searchLayout->setSpacing(6);

        auto *searchHeader=new QHBoxLayout;
        auto *searchTitle=new QLabel(QString::fromUtf8("Search & Replace / ค้นหาและแทนที่"));
        searchTitle->setObjectName("searchPanelTitle");
        searchTitle->setStyleSheet("font-weight: bold;");
        searchHeader->addWidget(searchTitle);
        searchHeader->addStretch();
        auto *searchPrevBtn=new QToolButton; searchPrevBtn->setText(QString::fromUtf8("▲")); searchPrevBtn->setToolTip(QString::fromUtf8("Previous match / ก่อนหน้า"));
        auto *searchNextBtn=new QToolButton; searchNextBtn->setText(QString::fromUtf8("▼")); searchNextBtn->setToolTip(QString::fromUtf8("Next match / ถัดไป"));
        auto *searchClearBtn=new QToolButton; searchClearBtn->setText(QString::fromUtf8("✕")); searchClearBtn->setToolTip(QString::fromUtf8("Clear / ล้าง"));
        searchHeader->addWidget(searchPrevBtn);
        searchHeader->addWidget(searchNextBtn);
        searchHeader->addWidget(searchClearBtn);
        searchLayout->addLayout(searchHeader);

        auto *findLayout=new QHBoxLayout;
        auto *findInput=new QLineEdit; findInput->setObjectName("findInput");
        findInput->setPlaceholderText(QString::fromUtf8("Find / ค้นหา..."));
        findLayout->addWidget(findInput,1);
        auto *matchCaseBtn=new QToolButton; matchCaseBtn->setText("Aa"); matchCaseBtn->setCheckable(true); matchCaseBtn->setToolTip(QString::fromUtf8("Match case / ตรงตามตัวพิมพ์"));
        auto *wholeWordBtn=new QToolButton; wholeWordBtn->setText("\\b"); wholeWordBtn->setCheckable(true); wholeWordBtn->setToolTip(QString::fromUtf8("Whole word / ทั้งคำ"));
        auto *regexBtn=new QToolButton; regexBtn->setText(".*"); regexBtn->setCheckable(true); regexBtn->setToolTip(QString::fromUtf8("Regular expression / นิพจน์ทั่วไป"));
        findLayout->addWidget(matchCaseBtn);
        findLayout->addWidget(wholeWordBtn);
        findLayout->addWidget(regexBtn);
        searchLayout->addLayout(findLayout);

        auto *replaceLayout=new QHBoxLayout;
        auto *replaceInput=new QLineEdit; replaceInput->setObjectName("replaceInput");
        replaceInput->setPlaceholderText(QString::fromUtf8("Replace / แทนที่..."));
        replaceLayout->addWidget(replaceInput,1);
        auto *replaceBtn=new QPushButton(QString::fromUtf8("Replace / แทนที่"));
        auto *replaceAllBtn=new QPushButton(QString::fromUtf8("Replace All / แทนที่ทั้งหมด"));
        replaceLayout->addWidget(replaceBtn);
        replaceLayout->addWidget(replaceAllBtn);
        searchLayout->addLayout(replaceLayout);

        auto *scopeLayout=new QHBoxLayout;
        auto *scopeCombo=new QComboBox;
        scopeCombo->addItem(QString::fromUtf8("Current page / หน้านี้"),"page");
        scopeCombo->addItem(QString::fromUtf8("Entire story / ทั้งเรื่อง"),"story");
        scopeLayout->addWidget(new QLabel(QString::fromUtf8("Scope / ขอบเขต:")));
        scopeLayout->addWidget(scopeCombo,1);
        auto *fieldCombo=new QComboBox;
        fieldCombo->addItem(QString::fromUtf8("Translation / คำแปล"),"translation");
        fieldCombo->addItem(QString::fromUtf8("Source / ต้นฉบับ"),"source");
        fieldCombo->addItem(QString::fromUtf8("Both / ทั้งสอง"),"both");
        scopeLayout->addWidget(new QLabel(QString::fromUtf8("Field / ฟิลด์:")));
        scopeLayout->addWidget(fieldCombo,1);
        searchLayout->addLayout(scopeLayout);

        auto *searchSummary=new QLabel(QString::fromUtf8("0 matches / 0 ผลลัพธ์"));
        searchSummary->setObjectName("searchSummary");
        searchLayout->addWidget(searchSummary);

        auto *searchResults=new QTreeWidget;
        searchResults->setObjectName("searchResultsTree");
        searchResults->setHeaderLabels({QString::fromUtf8("Block / กล่อง"),QString::fromUtf8("Match / ข้อความ")});
        searchResults->setRootIsDecorated(false);
        searchResults->setAlternatingRowColors(true);
        searchLayout->addWidget(searchResults,1);

        searchFind=findInput; searchReplacement=replaceInput; searchScope=scopeCombo; searchField=fieldCombo;
        searchCase=matchCaseBtn; searchWord=wholeWordBtn; searchRegex=regexBtn;
        searchTree=searchResults; searchSummaryLabel=searchSummary; searchReplaceOne=replaceBtn; searchReplaceAll=replaceAllBtn;
        matchCaseBtn->setObjectName("searchMatchCase"); wholeWordBtn->setObjectName("searchWholeWord"); regexBtn->setObjectName("searchRegex");
        scopeCombo->setObjectName("searchScope"); fieldCombo->setObjectName("searchField");
        replaceBtn->setObjectName("searchReplaceOne"); replaceAllBtn->setObjectName("searchReplaceAll");
        searchPreserve=new QToolButton;searchPreserve->setText("aA");searchPreserve->setCheckable(true);
        searchPreserve->setObjectName("searchPreserveCase");searchPreserve->setToolTip("Preserve case / รักษารูปแบบตัวพิมพ์");findLayout->addWidget(searchPreserve);
        scopeCombo->setCurrentIndex(1);
        searchTimer=new QTimer(this);searchTimer->setInterval(250);searchTimer->setSingleShot(true);
        connect(searchTimer,&QTimer::timeout,this,[this]() {querySearch();});
        connect(findInput,&QLineEdit::textChanged,this,[this]() {scheduleSearch();});
        for(auto *flag:{searchCase,searchWord,searchRegex,searchPreserve}) connect(flag,&QToolButton::toggled,this,[this]() {scheduleSearch();});
        connect(scopeCombo,&QComboBox::currentIndexChanged,this,[this]() {scheduleSearch();});
        connect(fieldCombo,&QComboBox::currentIndexChanged,this,[this]() {scheduleSearch();});
        connect(searchClearBtn,&QToolButton::clicked,this,[this]() {searchFind->clear();searchReplacement->clear();querySearch();});
        connect(searchResults,&QTreeWidget::itemClicked,this,[this](QTreeWidgetItem *item,int) {navigateSearch(searchTree->indexOfTopLevelItem(item));});
        connect(searchNextBtn,&QToolButton::clicked,this,[this]() {const int count=searchTree->topLevelItemCount();if(!count)return;const int index=(searchTree->indexOfTopLevelItem(searchTree->currentItem())+1)%count;searchTree->setCurrentItem(searchTree->topLevelItem(index));navigateSearch(index);});
        connect(searchPrevBtn,&QToolButton::clicked,this,[this]() {const int count=searchTree->topLevelItemCount();if(!count)return;const int index=(searchTree->indexOfTopLevelItem(searchTree->currentItem())-1+count)%count;searchTree->setCurrentItem(searchTree->topLevelItem(index));navigateSearch(index);});
        connect(replaceBtn,&QPushButton::clicked,this,[this]() {replaceSearch(false);});
        connect(replaceAllBtn,&QPushButton::clicked,this,[this]() {replaceSearch(true);});
        searchReplaceOne->setEnabled(false);searchReplaceAll->setEnabled(false);
        tabs->addTab(searchPanel,"Search");

        auto *ocrReviewPanel=new QWidget;
        ocrReviewPanel->setObjectName("workspaceOCRReviewPanel");
        auto *ocrReviewLayout=new QVBoxLayout(ocrReviewPanel);
        ocrReviewLayout->setContentsMargins(6,6,6,6);
        ocrReviewLayout->setSpacing(6);

        auto *ocrReadPageBtn=new QPushButton(QString::fromUtf8("Read this page with Ollama / อ่านหน้านี้ด้วย Ollama"));
        ocrReadPageBtn->setObjectName("ocrReadPageBtn");
        auto *ocrReadSelectedBtn=new QPushButton(QString::fromUtf8("Check selected text / ตรวจสอบข้อความที่เลือก"));
        ocrReadSelectedBtn->setObjectName("ocrReadSelectedBtn");
        ocrReviewLayout->addWidget(ocrReadPageBtn);
        ocrReviewLayout->addWidget(ocrReadSelectedBtn);

        auto *ocrStatus=new QLabel(QString::fromUtf8("Run a review when this page's OCR looks wrong.\nตรวจทานเมื่อ OCR ในหน้านี้ดูไม่ถูกต้อง"));
        ocrStatus->setObjectName("ocrReviewStatus");
        ocrStatus->setWordWrap(true);
        ocrReviewLayout->addWidget(ocrStatus);

        auto *legendRow=new QHBoxLayout; legendRow->setSpacing(8);
        auto addLegend=[legendRow](const QString &color,const QString &text) {
            auto *sample=new QFrame; sample->setFixedSize(12,12);
            sample->setStyleSheet(QString("background: transparent; border: 2px solid %1; border-radius: 3px;").arg(color));
            legendRow->addWidget(sample);
            legendRow->addWidget(new QLabel(text));
        };
        addLegend("#f6c344",QString::fromUtf8("Different OCR"));
        addLegend("#41b9ff",QString::fromUtf8("Missing text"));
        addLegend("#ff5d8f",QString::fromUtf8("Selected"));
        legendRow->addStretch();
        ocrReviewLayout->addLayout(legendRow);

        auto *locationHint=new QLabel(QString::fromUtf8("Click a row to locate it on the image.\nคลิกแถวเพื่อดูตำแหน่งบนภาพ"));
        locationHint->setWordWrap(true);
        ocrReviewLayout->addWidget(locationHint);

        auto *ocrTree=new QTreeWidget;
        ocrTree->setObjectName("ocrReviewTree");
        ocrTree->setHeaderLabels({QString::fromUtf8("Block / กล่อง"),QString::fromUtf8("Current OCR / OCR ปัจจุบัน"),QString::fromUtf8("Ollama read / Ollama อ่านได้")});
        ocrTree->setRootIsDecorated(false);
        ocrTree->setAlternatingRowColors(true);
        ocrReviewLayout->addWidget(ocrTree,1);

        auto *ocrActionLayout=new QHBoxLayout;
        auto *ocrAcceptSelectedBtn=new QPushButton(QString::fromUtf8("Accept selected / ยอมรับที่เลือก"));
        auto *ocrAcceptAllBtn=new QPushButton(QString::fromUtf8("Accept all differences / ยอมรับข้อแตกต่างทั้งหมด"));
        ocrActionLayout->addWidget(ocrAcceptSelectedBtn);
        ocrActionLayout->addWidget(ocrAcceptAllBtn);
        ocrReviewLayout->addLayout(ocrActionLayout);

        auto *ocrAddMissingBtn=new QPushButton(QString::fromUtf8("Add missing text / เพิ่มข้อความที่ขาด"));
        ocrReviewLayout->addWidget(ocrAddMissingBtn);

        auto *ocrRetranslateBtn=new QPushButton(QString::fromUtf8("Retranslate reviewed / แปลใหม่หลังตรวจทาน"));
        ocrReviewLayout->addWidget(ocrRetranslateBtn);

        connect(ocrTree,&QTreeWidget::itemClicked,this,[this](QTreeWidgetItem *item,int) {
            if(!item) return;
            bool ok=false;
            const int idx=item->data(0,Qt::UserRole).toInt(&ok);
            if(ok && idx>=0) selectRegion(idx);
        });
        connect(ocrReadPageBtn,&QPushButton::clicked,this,[this,ocrTree,ocrStatus]() {
            ocrTree->clear();
            const auto regions=state.value("regions").toArray();
            if(regions.isEmpty()) { ocrStatus->setText(QString::fromUtf8("No regions to review / ไม่มีพื้นที่ตรวจทาน")); return; }
            ocrStatus->setText(QString::fromUtf8("Found %1 regions to review / พบ %1 พื้นที่สำหรับตรวจทาน").arg(regions.size()));
            for(int i=0;i<regions.size();++i) {
                const auto r=regions[i].toObject();
                auto *item=new QTreeWidgetItem(ocrTree);
                item->setText(0,QString::fromUtf8("Block %1").arg(i+1));
                item->setText(1,r.value("text").toString());
                item->setText(2,r.value("text").toString());
                item->setData(0,Qt::UserRole,i);
            }
        });
        connect(ocrReadSelectedBtn,&QPushButton::clicked,this,[this,ocrStatus]() {
            if(selectedRegion<0) { ocrStatus->setText(QString::fromUtf8("Select a region first / กรุณาเลือกพื้นที่ก่อน")); return; }
            ocrStatus->setText(QString::fromUtf8("Checking block %1 / ตรวจสอบกล่อง %1").arg(selectedRegion+1));
        });
        tabs->addTab(ocrReviewPanel,"OCR review");

        auto *contextScroll=new QScrollArea;
        contextScroll->setObjectName("workspaceContextScroll");
        contextScroll->setWidgetResizable(true);
        contextScroll->setHorizontalScrollBarPolicy(Qt::ScrollBarAlwaysOff);
        contextScroll->setFrameShape(QFrame::NoFrame);

        auto *contextBody=new QWidget;
        auto *contextLayout=new QVBoxLayout(contextBody);
        contextLayout->setContentsMargins(10,10,10,10);
        contextLayout->setSpacing(8);

        auto *contextTitle=new QLabel(QString::fromUtf8("Project translation context / บริบทการแปลของเรื่อง"));
        contextTitle->setObjectName("contextPanelTitle");
        contextTitle->setStyleSheet("font-weight: bold; font-size: 13px;");
        contextLayout->addWidget(contextTitle);

        contextLayout->addWidget(new QLabel(QString::fromUtf8("Rules for this story / กฎการแปลเฉพาะเรื่องนี้:")));
        storyRules=new ComposingTextEdit; storyRules->setAcceptRichText(false); storyRules->setObjectName("storyRulesEdit");
        storyRules->setPlaceholderText(QString::fromUtf8("Additional translation rules for this story only.\nกฎการแปลเพิ่มเติมสำหรับเรื่องนี้เท่านั้น"));
        storyRules->setMaximumHeight(90);
        contextLayout->addWidget(storyRules);

        auto *glossaryHeader=new QHBoxLayout;
        glossaryHeader->addWidget(new QLabel(QString::fromUtf8("Glossary / คำศัพท์เฉพาะ:")));
        glossaryHeader->addStretch();
        auto *glossaryStatus=new QLabel(QString::fromUtf8("0 terms / 0 คำศัพท์"));
        storyGlossaryStatus=glossaryStatus;
        glossaryStatus->setObjectName("glossaryStatus");
        glossaryHeader->addWidget(glossaryStatus);
        contextLayout->addLayout(glossaryHeader);

        storyGlossary=new ComposingTextEdit; storyGlossary->setAcceptRichText(false);
        auto *glossary=storyGlossary; glossary->setObjectName("glossaryEdit");
        glossary->setPlaceholderText(QString::fromUtf8("One term per line, e.g. Sakura -> ซากุระ # character name\nบรรทัดละหนึ่งคำ เช่น Sakura -> ซากุระ # ชื่อตัวละคร"));
        glossary->setMinimumHeight(100);
        contextLayout->addWidget(glossary);

        contextLayout->addWidget(new QLabel(QString::fromUtf8("Story notes / บันทึกเรื่อง:")));
        storyNotes=new ComposingTextEdit; storyNotes->setAcceptRichText(false); storyNotes->setObjectName("storyNotesEdit");
        storyNotes->setPlaceholderText(QString::fromUtf8("Confirmed: A uses ฉัน-นาย with B in private, but polite speech with the boss...\nPeriod: A and B are only friends in chapter 1...\nบันทึกความสัมพันธ์ บริบทตัวละคร และน้ำเสียงการพูด"));
        storyNotes->setMinimumHeight(100);
        contextLayout->addWidget(storyNotes);
        storyApply=new QPushButton(QString::fromUtf8("Apply story context / ใช้บริบทเรื่อง"));
        storyApply->setObjectName("applyStoryContext");contextLayout->addWidget(storyApply);
        storyStatus=new QLabel;storyStatus->setObjectName("storyContextStatus");storyStatus->setWordWrap(true);contextLayout->addWidget(storyStatus);
        for(auto *editor:{storyRules,storyGlossary,storyNotes}) connect(editor,&QTextEdit::textChanged,this,[this]() {
            if(loading)return;
            const auto saved=state.value("story").toObject();
            storyDirty=storyRules->toPlainText()!=saved.value("rules").toString()
                || storyGlossary->toPlainText()!=saved.value("glossary").toString()
                || storyNotes->toPlainText()!=saved.value("notes").toString();
            storyStatus->setText(storyDirty?QString::fromUtf8("Draft changes — Apply or save the project / ใช้บริบทหรือบันทึกโปรเจค"):saved.value("validation").toString());
        });
        connect(storyApply,&QPushButton::clicked,this,[this]() {commit();});

        auto *memoryHeader=new QLabel(QString::fromUtf8("Story Memory / ความจำเรื่อง:"));
        memoryHeader->setStyleSheet("font-weight: bold;");
        contextLayout->addWidget(memoryHeader);
        storyAuto=new QCheckBox(QString::fromUtf8("Auto summarize pages / สรุปเรื่องอัตโนมัติ"));
        storyAuto->setObjectName("autoStoryMemoryEnabled");
        storyAuto->setToolTip(QString::fromUtf8("After full-page translation, keep source-backed facts every four pending source pages.\nเก็บข้อเท็จจริงจากต้นฉบับทุกสี่หน้าหลังแปลทั้งหน้า"));
        contextLayout->addWidget(storyAuto);
        connect(storyAuto,&QCheckBox::toggled,this,[this](bool enabled) {
            if(loading)return;
            if((pending() && !commit()) || !send({{"action","story_auto"},{"enabled",enabled}})) {
                QSignalBlocker blocker(storyAuto);storyAuto->setChecked(state.value("story").toObject().value("auto_enabled").toBool());
            }
        });
        storyMemory=new QTextEdit;storyMemory->setAcceptRichText(false);storyMemory->setReadOnly(true);
        storyMemory->setObjectName("automaticStoryMemory");storyMemory->setMinimumHeight(100);
        contextLayout->addWidget(storyMemory);
        storyMemoryStatus=new QLabel;storyMemoryStatus->setWordWrap(true);contextLayout->addWidget(storyMemoryStatus);

        rememberCorrection=new QPushButton(QString::fromUtf8("Remember this correction for this story / จดจำการแก้ไขนี้"));
        rememberCorrection->setObjectName("rememberCorrectionBtn");
        rememberCorrection->setToolTip(QString::fromUtf8("Select a corrected text object. The selected AI model suggests a note or glossary entry for you to review before saving.\nเลือกกล่องข้อความที่แก้ไขแล้วเพื่อเสนอแนะบันทึกหรือคำศัพท์"));
        rememberCorrection->setEnabled(false);
        contextLayout->addWidget(rememberCorrection);

        correctionStatus=new QLabel(QString::fromUtf8("Apply a corrected text object, then suggest a note or glossary entry.\nใช้การแก้ไขข้อความก่อนเสนอแนะบันทึก"));
        correctionStatus->setObjectName("correctionStatus");
        correctionStatus->setWordWrap(true);
        contextLayout->addWidget(correctionStatus);
        connect(rememberCorrection,&QPushButton::clicked,this,[this]() {
            if((pending() && !commit()) || state.value("busy").toBool())return;
            send({{"action","correction_suggest"},{"id",selectedId},{"plain",text->toPlainText()},
                {"config",translationSettings->config()},{"options",translationSettings->options()}});
        });

        storyRebuild=new QPushButton(QString::fromUtf8("Rebuild story memory / สร้างความจำเรื่องใหม่"));
        auto *rebuildMemoryBtn=storyRebuild;
        rebuildMemoryBtn->setObjectName("rebuildStoryMemoryBtn");
        contextLayout->addWidget(rebuildMemoryBtn);
        storyClear=new QPushButton(QString::fromUtf8("Clear story memory / ล้างความจำเรื่อง"));
        storyClear->setObjectName("clearStoryMemoryBtn");contextLayout->addWidget(storyClear);
        connect(storyRebuild,&QPushButton::clicked,this,[this]() {
            if((pending() && !commit()) || state.value("busy").toBool())return;
            send({{"action","story_rebuild"},{"config",translationSettings->config()},{"options",translationSettings->options()}});
        });
        connect(storyClear,&QPushButton::clicked,this,[this]() {
            if((pending() && !commit()) || state.value("busy").toBool())return;
            send({{"action","story_clear"}});
        });

        contextLayout->addStretch();
        contextScroll->setWidget(contextBody);
        tabs->addTab(contextScroll,"Story context");

        split->addWidget(tabs); split->setStretchFactor(0,40); split->setStretchFactor(1,80); split->setStretchFactor(2,10); split->setSizes({150,650,320});
        workspaceLayout->addWidget(split,1); setCentralWidget(shell);
        connect(tabs,&QTabWidget::currentChanged,this,[this](int index) {
            if(searchRailBtn) {
                QSignalBlocker blocker(searchRailBtn);
                searchRailBtn->setChecked(index==2);
            }
            if(!loading && pending()) commit();
        });
        connect(objects->model(),&QAbstractItemModel::rowsMoved,this,[this](const QModelIndex &,int,int,const QModelIndex &,int) {
            if(loading) return;
            for(int i=0;i<objects->count();++i) {
                const auto id=objects->item(i)->data(Qt::UserRole).toString();
                for(auto *item:scene->items()) if(auto *p=dynamic_cast<Proxy *>(item)) {
                    if(p->id==id) p->setZValue(i+1+1000000);
                }
            }
        });
        connect(layersRefresh,&QPushButton::clicked,this,[this]() {
            if(loading) return;
            if(auto *entry=objects->currentItem()) select(entry->data(Qt::UserRole).toString());
        });
        regionCount=new QLabel(this); statusBar()->addPermanentWidget(regionCount);
        pollTimer=new QTimer(this); pollTimer->setInterval(30);
        connect(pollTimer,&QTimer::timeout,this,[this]() { pollDetection(); });
        modelPollTimer=new QTimer(this); modelPollTimer->setInterval(30);
        connect(modelPollTimer,&QTimer::timeout,this,[this]() {send({{"action","models_poll"}});});
        translationSettings->modelAction=[this](const QJsonObject &action) {
            send(action); modelAvailability();
            if(translationSettings->modelsBusy()) modelPollTimer->start();
        };
        connect(apply,&QPushButton::clicked,this,[this]() { commit(); });
        connect(pages,&QListWidget::currentRowChanged,this,[this](int page) { if(!loading && page>=0) { if(pending() && !commit()) {QSignalBlocker blocker(pages);pages->setCurrentRow(state.value("ordinal").toInt());return;} if(!send({{"action","page"},{"ordinal",page}})) {QSignalBlocker blocker(pages);pages->setCurrentRow(state.value("ordinal").toInt());} } });
        connect(objects,&QListWidget::currentItemChanged,this,[this](QListWidgetItem *current,QListWidgetItem *) { const auto id=current?current->data(Qt::UserRole).toString():QString(); select(id); for(auto *item:scene->items()) if(auto *p=dynamic_cast<Proxy *>(item)) p->setSelected(p->id==selectedId); });
        connect(scene,&QGraphicsScene::selectionChanged,this,[this]() {
            if(loading) return; const auto selectedItems=scene->selectedItems();
            if(!selectedItems.isEmpty()) if(auto *p=dynamic_cast<Proxy *>(selectedItems.first())) {
                if(auto *match=object(p->id)) objects->setCurrentItem(match);
            }
        });
        connect(source,&QTextEdit::textChanged,this,[this]() { if(!loading) sourceDirty=true; });
        connect(text->document(),&QTextDocument::contentsChange,this,[this](int position,int removed,int added) {
            if(loading) return; textDirty=true;
            QJsonArray mapped;
            for(const auto &v:outlines) {
                auto o=v.toObject();
                if(o.value("type").toString()=="full_document") { o["start"]=0; o["end"]=text->document()->characterCount()-1; }
                else {
                    auto map=[&](int value) { return value<=position?value:(value>=position+removed?value+added-removed:position+added); };
                    o["start"]=map(o.value("start").toInt()); o["end"]=map(o.value("end").toInt());
                }
                if(o.value("end").toInt()>=o.value("start").toInt()) mapped.append(o);
            }
            outlines=mapped;
        });
    }
    void updatePage(const QJsonObject &request,const unsigned char *pixels,size_t length) {
        const bool preserveStoryDraft=(storyDirty||storyComposing()) && state.value("project_epoch")==request.value("project_epoch");
        const bool searchChanged=state.value("revision")!=request.value("revision") || state.value("ordinal")!=request.value("ordinal") || state.value("project_epoch")!=request.value("project_epoch");
        const int w=request.value("width").toInt(), h=request.value("height").toInt();
        if(w<1||h<1||w>16384||h>16384||static_cast<size_t>(w)*h>64000000||length!=static_cast<size_t>(w)*h*4||!pixels) throw std::runtime_error("invalid editor raster");
        loading=true; const bool different=request.value("ordinal")!=state.value("ordinal"); state=request;
        const int previousRegion=different ? -1 : selectedRegion;
        const auto previousRegionId=selectedRegionId;
        if(pages->count()!=request.value("page_count").toInt()) {
            pages->clear(); for(int i=0;i<request.value("page_count").toInt();++i) { auto *item=new QListWidgetItem(QString("%1").arg(i+1),pages); item->setFlags(item->flags()|Qt::ItemIsUserCheckable); item->setCheckState(Qt::Unchecked); }
        }
        pages->setCurrentRow(request.value("ordinal").toInt()); scene->clear();
        strokeItems.clear(); currentStrokeItem = nullptr;
        const QImage image(pixels,w,h,w*4,QImage::Format_RGBA8888); scene->addPixmap(QPixmap::fromImage(image)); scene->setSceneRect(0,0,w,h);
        if(request.value("page_count").toInt()==0) {
            scene->addText(QString::fromUtf8("Open project or New from images\nเปิดโปรเจคหรือสร้างจากภาพ"));
            scene->setSceneRect(0,0,640,240);
        }
        for(auto *action:projectActions) action->setEnabled(request.value("page_count").toInt()>0);
        loadLanguages();
        const bool busy=request.value("busy").toBool();
        if(progressBar) {
            progressBar->setVisible(busy);
            if(busy) progressBar->setRange(0, 0);
            else { progressBar->setRange(0, 100); progressBar->setValue(0); }
        }
        detectAction->setEnabled(request.value("page_count").toInt()>0 && !busy);
        if(runAllAction) runAllAction->setEnabled(request.value("page_count").toInt()>0 && !busy);
        cancelAction->setEnabled(busy);
        if(busy) pollTimer->start(); else pollTimer->stop();
        const auto regions=request.value("regions").toArray();
        ocrEngine->setEnabled(request.value("page_count").toInt()>0 && !busy);
        ocrAction->setEnabled(request.value("page_count").toInt()>0 && !regions.isEmpty() && !busy);
        cleaner->setEnabled(request.value("page_count").toInt()>0 && !busy);
        cleanAction->setEnabled(request.value("page_count").toInt()>0 && !regions.isEmpty() && !busy);
        translateAction->setEnabled(request.value("page_count").toInt()>0 && !regions.isEmpty() && !busy);
        modelAvailability();
        settingsAction->setEnabled(!busy);
        regionCount->setText(QString::fromUtf8("Regions / พื้นที่: %1").arg(regions.size()));
        for(const auto &value:regions) {
            const auto region=value.toObject();
            const auto bounds=region.value("xyxy").toArray();
            if(bounds.size()!=4) continue;
            bool valid=true;
            for(const auto &coordinate:bounds) valid=valid && coordinate.isDouble() && std::isfinite(coordinate.toDouble());
            const auto angle=region.value("angle").toDouble();
            if(!valid || !std::isfinite(angle) || bounds[2].toDouble()<=bounds[0].toDouble() || bounds[3].toDouble()<=bounds[1].toDouble()) continue;
            const QRectF rect(QPointF(bounds[0].toDouble(),bounds[1].toDouble()),QPointF(bounds[2].toDouble(),bounds[3].toDouble()));
            auto *overlay=new RegionOverlay(rect);
            const int index=region.value("index").toInt(-1); overlay->index=index;
            overlay->selectRegion=[this,index]() { selectRegion(index); };
            QPen pen(QColor("#ffd43b"),1,Qt::DashLine); pen.setCosmetic(true);
            overlay->setPen(pen); overlay->setBrush(Qt::NoBrush);
            overlay->setTransformOriginPoint(rect.center()); overlay->setRotation(angle);
            overlay->setZValue(999999); scene->addItem(overlay);
        }
        objects->clear(); const auto states=request.value("items").toArray(), geometry=request.value("geometry").toArray();
        for(qsizetype i=0;i<states.size();++i) {
            const auto item=states[i].toObject(); const auto id=item.value("object_id").toString();
            QTextDocument label; label.setHtml(item.value("text").toString());
            const auto snippet=label.toPlainText().simplified().left(45);
            auto *entry=new QListWidgetItem(QString("%1. %2").arg(i+1).arg(snippet),objects); entry->setData(Qt::UserRole,id);
            if(i>=geometry.size()) throw std::runtime_error("missing object bounds");
            const auto b=geometry[i].toObject().value("scene_bounds").toArray(); if(b.size()!=4) throw std::runtime_error("invalid object bounds");
            auto *proxy=new Proxy(QRectF(b[0].toDouble(),b[1].toDouble(),b[2].toDouble(),b[3].toDouble()));
            proxy->id=id; proxy->plain=label.toPlainText(); proxy->setZValue(item.value("z_value").toDouble(1)+1000000); proxy->send=[this](QJsonObject a){send(a);};
            proxy->onDoubleClick=[this,id](){
                if(auto *match=object(id)) objects->setCurrentItem(match);
                if(text){ text->setFocus(); text->selectAll(); }
            };
            scene->addItem(proxy);
            if(item.value("layout_overflow").toBool()) {
                auto *warning=scene->addSimpleText("!"); warning->setBrush(QColor("#ff9b21"));
                warning->setFlag(QGraphicsItem::ItemIgnoresTransformations); warning->setAcceptedMouseButtons(Qt::NoButton);
                warning->setZValue(proxy->zValue()+1); warning->setPos(b[0].toDouble()-8,b[1].toDouble()-18);
                warning->setToolTip(QString::fromUtf8("Text exceeds its frame. Resize the frame or edit the text.\nข้อความล้นกรอบ ปรับขนาดกรอบหรือแก้ไขข้อความ"));
            }
        }
        undoAction->setEnabled(request.value("undo").toInt()>0); redoAction->setEnabled(request.value("redo").toInt()>0);
        textDirty=false; sourceDirty=false; changedGeometry.clear(); loading=false;
        auto *match=object(selectedId);
        if(preserveStoryDraft) {
            // A status refresh must not synchronously commit a draft from inside the Rust callback.
            QSignalBlocker selectionBlock(objects);
            if(!different&&match) objects->setCurrentItem(match);
        }
        else if(!different&&match) objects->setCurrentItem(match);
        else if(previousRegion>=0 && !regionAt(previousRegion).isEmpty() && regionAt(previousRegion).value("object_id")==previousRegionId) selectRegion(previousRegion);
        else if(objects->count()) objects->setCurrentRow(0); else select({});
        if(different) view->fitInView(scene->sceneRect(),Qt::KeepAspectRatio);
        statusBar()->showMessage(request.value("status").toString());
        const auto story=request.value("story").toObject();
        if(!preserveStoryDraft) {
            QSignalBlocker rulesBlock(storyRules),glossaryBlock(storyGlossary),notesBlock(storyNotes);
            storyRules->setPlainText(story.value("rules").toString());storyGlossary->setPlainText(story.value("glossary").toString());storyNotes->setPlainText(story.value("notes").toString());
            storyRules->composing=false;storyGlossary->composing=false;storyNotes->composing=false;storyDirty=false;
            storyGlossaryStatus->setText(story.value("term_count").isDouble()?QString("%1 terms / คำศัพท์").arg(story.value("term_count").toInt()):QString("Invalid glossary / คำศัพท์ไม่ถูกต้อง"));
            storyStatus->setText(story.value("validation").toString());
        }
        for(auto *editor:{storyRules,storyGlossary,storyNotes}) editor->setEnabled(story.value("editable").toBool());
        storyApply->setEnabled(story.value("editable").toBool());
        const auto memory=story.value("automatic_memory").toString();
        if(storyMemory->toPlainText()!=memory)storyMemory->setPlainText(memory);
        {QSignalBlocker blocker(storyAuto);storyAuto->setChecked(story.value("auto_enabled").toBool());}
        storyAuto->setEnabled(!busy && story.value("auto_editable").toBool());
        storyMemoryStatus->setText(story.value("auto_error").toString(story.value("memory_error").toString(story.value("memory_progress").toString())));
        const bool memoryEnabled=request.value("page_count").toInt()>0 && !busy && story.value("memory_valid").toBool();
        storyRebuild->setEnabled(memoryEnabled);storyClear->setEnabled(memoryEnabled);
        correctionAvailability();scheduleCorrectionReview();
        if(searchChanged && searchTimer && !searchFind->text().trimmed().isEmpty()) scheduleSearch();
    }
protected:
    void closeEvent(QCloseEvent *event) override {
        if(pending() && !commit()) {closeWhenIdle=false;event->ignore();return;}
        if(state.value("busy").toBool()) {
            closeWhenIdle=true;
            send({{"action","cancel"}});
            translationSettings->cancelModels();
            if(!state.value("busy").toBool()) QTimer::singleShot(0,this,[this]() {
                if(closeWhenIdle && !state.value("busy").toBool()) {closeWhenIdle=false;close();}
            });
            event->ignore(); return;
        }
        if(translationSettings->modelsBusy()) {
            closeWhenIdle=true; translationSettings->cancelModels(); event->ignore(); return;
        }
        if(state.value("dirty").toBool() && QMessageBox::question(this,"Unsaved changes","Close without saving a copy?",QMessageBox::Yes|QMessageBox::No)==QMessageBox::No) { event->ignore(); return; }
        QMainWindow::closeEvent(event);
    }
};

void CanvasView::mousePressEvent(QMouseEvent *event) {
    if (editor && !editor->currentDrawingTool.isEmpty() && event->button() == Qt::LeftButton) {
        const QPointF scenePos = mapToScene(event->pos());
        if (editor->currentDrawingTool == "brush") {
            const int size = editor->brushSlider ? editor->brushSlider->value() : 25;
            editor->currentStrokePath = QPainterPath(scenePos);
            editor->currentStrokePath.lineTo(scenePos);
            auto *item = new QGraphicsPathItem();
            item->setPath(editor->currentStrokePath);
            item->setPen(QPen(QColor(255, 0, 0, 128), size, Qt::SolidLine, Qt::RoundCap, Qt::RoundJoin));
            item->setZValue(999998);
            scene()->addItem(item);
            editor->currentStrokeItem = item;
            editor->strokeItems.append(item);
            event->accept();
            return;
        } else if (editor->currentDrawingTool == "repair") {
            if (event->modifiers() & Qt::AltModifier) {
                const QPoint pt = scenePos.toPoint();
                for (auto *item : scene()->items()) {
                    if (auto *pixmapItem = dynamic_cast<QGraphicsPixmapItem *>(item)) {
                        const QImage img = pixmapItem->pixmap().toImage();
                        if (img.rect().contains(pt)) {
                            editor->repairColor = img.pixelColor(pt);
                            break;
                        }
                    }
                }
                event->accept();
                return;
            } else {
                const int size = editor->brushSlider ? editor->brushSlider->value() : 25;
                editor->currentStrokePath = QPainterPath(scenePos);
                editor->currentStrokePath.lineTo(scenePos);
                auto *item = new QGraphicsPathItem();
                item->setPath(editor->currentStrokePath);
                item->setPen(QPen(editor->repairColor, size, Qt::SolidLine, Qt::RoundCap, Qt::RoundJoin));
                item->setZValue(999997);
                scene()->addItem(item);
                editor->currentStrokeItem = item;
                editor->strokeItems.append(item);
                event->accept();
                return;
            }
        } else if (editor->currentDrawingTool == "eraser") {
            const int size = editor->brushSlider ? editor->brushSlider->value() : 25;
            const QRectF eraseRect(scenePos.x() - size / 2.0, scenePos.y() - size / 2.0, size, size);
            QList<QGraphicsPathItem *> toRemove;
            for (auto *item : editor->strokeItems) {
                if (item && (item->sceneBoundingRect().intersects(eraseRect) || eraseRect.contains(item->sceneBoundingRect().center()))) {
                    scene()->removeItem(item);
                    toRemove.append(item);
                }
            }
            for (auto *item : toRemove) {
                editor->strokeItems.removeAll(item);
                delete item;
            }
            event->accept();
            return;
        }
    }
    QGraphicsView::mousePressEvent(event);
}

void CanvasView::mouseMoveEvent(QMouseEvent *event) {
    if (editor && !editor->currentDrawingTool.isEmpty() && (event->buttons() & Qt::LeftButton)) {
        const QPointF scenePos = mapToScene(event->pos());
        if (editor->currentStrokeItem) {
            editor->currentStrokePath.lineTo(scenePos);
            editor->currentStrokeItem->setPath(editor->currentStrokePath);
            event->accept();
            return;
        } else if (editor->currentDrawingTool == "eraser") {
            const int size = editor->brushSlider ? editor->brushSlider->value() : 25;
            const QRectF eraseRect(scenePos.x() - size / 2.0, scenePos.y() - size / 2.0, size, size);
            QList<QGraphicsPathItem *> toRemove;
            for (auto *item : editor->strokeItems) {
                if (item && (item->sceneBoundingRect().intersects(eraseRect) || eraseRect.contains(item->sceneBoundingRect().center()))) {
                    scene()->removeItem(item);
                    toRemove.append(item);
                }
            }
            for (auto *item : toRemove) {
                editor->strokeItems.removeAll(item);
                delete item;
            }
            event->accept();
            return;
        }
    }
    QGraphicsView::mouseMoveEvent(event);
}

void CanvasView::mouseReleaseEvent(QMouseEvent *event) {
    if (editor && !editor->currentDrawingTool.isEmpty()) {
        editor->currentStrokeItem = nullptr;
        event->accept();
        return;
    }
    QGraphicsView::mouseReleaseEvent(event);
}

static Editor *activeEditor=nullptr;
extern "C" int moxzk_editor_search(const char *json,size_t length) noexcept {
    try {if(!activeEditor || length>16*1024*1024)return 2;activeEditor->searchUpdated(parse(json,length));return 0;}
    catch(...) {return 1;}
}
extern "C" int moxzk_editor_models(const char *json,size_t length) noexcept {
    try {
        if(!activeEditor) return 2;
        activeEditor->modelsUpdated(parse(json,length)); return 0;
    } catch(...) { return 1; }
}
static void layoutSelfTest(Editor &editor) {
    auto require=[](bool condition,const char *message) { if(!condition) throw std::runtime_error(message); };
    auto *tabs=editor.findChild<QTabWidget *>("workspaceRightTabs");
    auto *scroll=editor.findChild<QScrollArea *>("workspaceToolsScroll");
    auto *header=editor.findChild<QToolBar *>("workspaceToolbar");
    auto *split=editor.findChild<QSplitter *>("workspaceSplitter");
    auto *workspace=editor.findChild<QWidget *>("workspace");
    auto *rail=editor.findChild<QWidget *>("navigationRail");
    require(tabs && tabs->count()==5 && tabs->currentIndex()==0 && tabs->tabText(0)=="Tools" && tabs->tabText(1)=="Text layers" && tabs->tabText(2)=="Search" && tabs->tabText(3)=="OCR review" && tabs->tabText(4)=="Story context","native right tab order/default changed");
    require((tabs->widget(1)==editor.objects || tabs->widget(1)->findChild<QListWidget *>()==editor.objects) && scroll && scroll->widgetResizable() && scroll->horizontalScrollBarPolicy()==Qt::ScrollBarAlwaysOff,"native layers/tools scroll placement changed");
    require(scroll->widget()->isAncestorOf(editor.source) && scroll->widget()->isAncestorOf(editor.text) && scroll->widget()->isAncestorOf(editor.rotation),"native text or typography outside tools scroll");
    require(editor.source->height()==105 && editor.text->height()==105 && editor.source->minimumWidth()==60 && editor.text->minimumWidth()==60 && editor.source->parentWidget()==editor.text->parentWidget(),"paired source/translation editor placement differs");
    auto *typography=qobject_cast<QGroupBox *>(editor.rotation->parentWidget());
    require(typography && typography->title()=="Typography" && editor.family->parentWidget()==typography,"rotation left Typography");
    const auto cards=scroll->widget()->findChildren<QGroupBox *>(QString(),Qt::FindDirectChildrenOnly);
    require(cards.size()==4 && cards[0]->objectName()=="textTranslationCard" && cards[1]==typography && cards[2]->title()=="Box Drawing" && cards[3]->title()=="Inpainting","native tools card order changed");
    require(cards[0]->isAncestorOf(editor.sourceLanguage) && cards[0]->isAncestorOf(editor.targetLanguage) && cards[0]->isAncestorOf(editor.allLanguages),"page language controls outside Text & Translation");
    const auto addButtons=tabs->widget(0)->findChildren<QToolButton *>();
    require(std::any_of(addButtons.begin(),addButtons.end(),[&](QToolButton *button){return button->defaultAction()==editor.addTextAction && !scroll->isAncestorOf(button);}),"Add text does not stay above tools scroll");
    require(header && header->actions()==QList<QAction *>{editor.detectAction,editor.ocrAction,editor.translateAction,editor.cleanAction,editor.cancelAction},"workspace processing order changed");
    require(workspace && workspace->isAncestorOf(header) && workspace->isAncestorOf(split) && rail && !split->isAncestorOf(rail),"native rail/workspace structure changed");
    require(editor.findChildren<QToolBar *>().size()==1,"unexpected permanent project/cleaning toolbar");
    auto *title=editor.findChild<QWidget *>("editorTitle");
    require(title && title->findChildren<QToolButton *>().size()==2,"Undo/Redo title area missing");
    auto *settingsContent=editor.settingsDialog->findChild<QWidget *>("settingsToolsContent");
    require(settingsContent && settingsContent->isAncestorOf(editor.ocrEngine) && settingsContent->isAncestorOf(editor.cleaner),"engine selectors outside Settings Tools");
    require(settingsContent->isAncestorOf(editor.translationSettings->detectorCombo) && settingsContent->isAncestorOf(editor.translationSettings->useGpuCheck) && settingsContent->isAncestorOf(editor.translationSettings->hdStrategyCombo),"tools selectors outside Settings Tools");
    auto *categories=editor.settingsDialog->findChild<QListWidget *>("settingsCategories");
    require(categories && categories->count()==6,"settings categories count changed");
    const auto before=editor.state;
    const auto ocr=editor.ocrEngine->currentData(), cleaner=editor.cleaner->currentData();
    const bool ocrEnabled=editor.ocrEngine->isEnabled(), cleanerEnabled=editor.cleaner->isEnabled();
    const bool detectEnabled=editor.detectAction->isEnabled(), recognizeEnabled=editor.ocrAction->isEnabled(), cleanEnabled=editor.cleanAction->isEnabled(), cancelEnabled=editor.cancelAction->isEnabled();
    bool opened=false, snapshotSaved=false;
    const auto snapshot=editor.state.value("self_test").toObject().value("snapshot").toString();
    const bool hidden=editor.settingsDialog->testAttribute(Qt::WA_DontShowOnScreen);
    editor.settingsDialog->setAttribute(Qt::WA_DontShowOnScreen,true);
    QTimer::singleShot(0,editor.settingsDialog,[&]() {
        opened=editor.settingsDialog->isVisible();
        if(!snapshot.isEmpty()) snapshotSaved=editor.settingsDialog->grab().save(QFileInfo(snapshot).dir().filePath("settings.png"));
        editor.settingsDialog->reject();
    });
    editor.settingsAction->trigger();
    editor.settingsDialog->setAttribute(Qt::WA_DontShowOnScreen,hidden);
    require(opened && !editor.settingsDialog->isVisible(),"Settings action did not open/close modal dialog");
    require(snapshot.isEmpty() || snapshotSaved,"Settings snapshot failed");
    require(editor.state==before && editor.ocrEngine->currentData()==ocr && editor.cleaner->currentData()==cleaner,"opening Settings changed document or engine selections");
    require(editor.ocrEngine->isEnabled()==ocrEnabled && editor.cleaner->isEnabled()==cleanerEnabled && editor.detectAction->isEnabled()==detectEnabled && editor.ocrAction->isEnabled()==recognizeEnabled && editor.cleanAction->isEnabled()==cleanEnabled && editor.cancelAction->isEnabled()==cancelEnabled,"opening Settings changed processing availability");
}
extern "C" int moxzk_editor_update(const char *json,size_t length,const unsigned char *rgba,size_t rgbaLength) noexcept {
    try { if(!activeEditor) return 2; activeEditor->updatePage(parse(json,length),rgba,rgbaLength); return 0; } catch(...) { return 1; }
}
extern "C" void moxzk_editor_status(const char *message,size_t length) noexcept {
    if(activeEditor && message && length<65536) activeEditor->statusBar()->showMessage(QString::fromUtf8(message,length));
}
extern "C" int moxzk_editor_export_progress(size_t current, size_t total) noexcept {
    try {
        if (!activeEditor) return 0;
        return activeEditor->onExportProgress(current, total);
    } catch (...) {
        return 0;
    }
}
extern "C" int moxzk_editor_uuid(char *buffer,size_t length) noexcept {
    try {
        auto *app=qobject_cast<QApplication *>(QApplication::instance());
        if(!buffer || length<32 || !app || QThread::currentThread()!=app->thread()) return 2;
        const auto identity=QUuid::createUuid().toString(QUuid::Id128).toLatin1();
        if(identity.size()!=32) return 1;
        std::memcpy(buffer,identity.constData(),32);
        return 0;
    } catch(...) { return 1; }
}
extern "C" int moxzk_editor_renderable(const char *text,size_t length) noexcept {
    try {
        if(!text || length>1024*1024) return -1;
        const auto codepoints=QString::fromUtf8(text,static_cast<qsizetype>(length)).toUcs4();
        for(auto codepoint:codepoints) if(QChar::isLetterOrNumber(codepoint)) return 1;
        return 0;
    } catch(...) { return -1; }
}
static void waitForProcessing(Editor &editor,const QString &expected,int failures) {
    auto require=[](bool condition,const char *message) { if(!condition) throw std::runtime_error(message); };
    QEventLoop loop;
    QTimer watcher,deadline,grace;
    bool timedOut=false;
    watcher.setInterval(30); deadline.setSingleShot(true); grace.setSingleShot(true);
    QObject::connect(&watcher,&QTimer::timeout,&loop,[&]() {
        if(!editor.state.value("busy").toBool()) loop.quit();
    });
    QObject::connect(&deadline,&QTimer::timeout,&loop,[&]() {
        timedOut=true;
        editor.send({{"action","cancel"}});
        grace.start(10000);
    });
    QObject::connect(&grace,&QTimer::timeout,&loop,&QEventLoop::quit);
    watcher.start(); deadline.start(60000); loop.exec();
    require(!timedOut,"processing selftest timed out; cancellation requested");
    require(!editor.state.value("busy").toBool(),"processing selftest left worker busy");
    require(editor.failures==failures,"processing callback failed");
    const auto outcome=editor.state.value("detection_outcome").toObject();
    if(outcome.value("status").toString()!=expected) throw std::runtime_error(QString("processing expected %1, received %2: %3").arg(expected,outcome.value("status").toString(),outcome.value("message").toString()).toStdString());
    require(editor.detectAction->isEnabled() && !editor.cancelAction->isEnabled(),"processing controls did not return idle");
    require(editor.ocrEngine->isEnabled() && editor.ocrAction->isEnabled(),"OCR controls did not return idle");
    require(editor.cleaner->isEnabled() && editor.cleanAction->isEnabled(),"cleaning controls did not return idle");
    require(editor.translateAction->isEnabled(),"translation controls did not return idle");
}
static void processingImeEdit(Editor &editor) {
    auto require=[](bool condition,const char *message) { if(!condition) throw std::runtime_error(message); };
    const auto committedText=QString::fromUtf8("ทดสอบ IME");
    const auto sourceBefore=editor.source->toPlainText();
    const auto regionsBefore=editor.state.value("regions");
    require(editor.source->isEnabled(),"processing manual text has no canonical source");
    QInputMethodEvent sourcePreedit(committedText,{}); QApplication::sendEvent(editor.source,&sourcePreedit);
    require(editor.source->composing && editor.pending() && !editor.pollDetection().value("can_apply").toBool(),"processing poll allowed source preedit refresh");
    require(editor.source->toPlainText()==sourceBefore && editor.state.value("regions")==regionsBefore,"processing changed source composition data");
    QInputMethodEvent sourceCancel; QApplication::sendEvent(editor.source,&sourceCancel);
    require(!editor.source->composing && editor.source->toPlainText()==sourceBefore,"source preedit cancellation changed content");
    const auto beforePreedit=editor.selected;
    const auto beforePlain=editor.text->toPlainText();
    const auto beforeItems=editor.state.value("items");
    auto composingPlain=beforePlain;
    const auto replacement=editor.text->textCursor();
    // Qt removes the selected range before displaying non-document preedit text.
    if(replacement.hasSelection()) composingPlain.remove(replacement.selectionStart(),replacement.selectionEnd()-replacement.selectionStart());
    QInputMethodEvent preedit(committedText,{}); QApplication::sendEvent(editor.text,&preedit);
    require(editor.text->composing && editor.pending(),"preedit was not protected");
    require(!editor.pollDetection().value("can_apply").toBool() && editor.text->composing && editor.selected==beforePreedit && editor.text->toPlainText()==composingPlain && editor.state.value("items")==beforeItems && editor.state.value("regions")==regionsBefore,"poll allowed refresh or changed active preedit");
    const bool committed=editor.commit();
    if(editor.text->composing) {
        require(!committed && editor.selected==beforePreedit && editor.text->toPlainText()==composingPlain && editor.state.value("items")==beforeItems && editor.state.value("regions")==regionsBefore,"uncommitted preedit changed persistent data");
        QInputMethodEvent ime; ime.setCommitString(committedText); QApplication::sendEvent(editor.text,&ime);
    } else {
        require(committed && editor.text->toPlainText()==committedText,"platform commit lost composed text");
    }
    require(!editor.text->composing && editor.text->toPlainText()==committedText,"IME commit did not preserve actual text");
    editor.apply->click();
    require(!editor.pending(),"committed IME text was not applied");
}
static void languageSelfTest(Editor &editor,const QJsonObject &test) {
    auto require=[](bool condition,const char *message) { if(!condition) throw std::runtime_error(message); };
    require(editor.pages->count()==2 && editor.sourceLanguage->currentData()=="English" && editor.targetLanguage->currentData()=="Thai","language fixture startup differs");
    require(editor.sourceLanguage->count()==11 && editor.targetLanguage->count()==27,"language catalog differs");
    const auto originalItems=editor.state.value("items"), originalRegions=editor.state.value("regions");
    const auto originalId=editor.selectedId;
    const auto initialUndo=editor.state.value("undo");
    auto choose=[&](QComboBox *combo,const QString &value) {
        const int index=combo->findData(value); require(index>=0,"missing language choice");
        combo->setCurrentIndex(index); combo->activated(index);
        require(combo->currentData()==value,"language choice not persisted");
    };
    auto unchanged=[&]() {require(editor.state.value("items")==originalItems && editor.state.value("regions")==originalRegions,"language change modified source or lettering");};
    choose(editor.sourceLanguage,"Japanese"); choose(editor.targetLanguage,"Arabic"); unchanged();
    require(editor.text->document()->defaultTextOption().textDirection()==Qt::RightToLeft && !editor.pending(),"target input direction or dirty state differs");
    require(editor.state.value("undo")==initialUndo && editor.selectedId==originalId,"language change changed history or selection");
    editor.pages->setCurrentRow(1);
    require(editor.sourceLanguage->currentData()==QString::fromUtf8("Legacy source เก่า") && editor.targetLanguage->currentData()=="English" && editor.text->document()->defaultTextOption().textDirection()==Qt::LeftToRight,"page languages did not load without normalization");
    editor.pages->setCurrentRow(0);
    require(editor.sourceLanguage->currentData()=="Japanese" && editor.targetLanguage->currentData()=="Arabic","page language navigation lost edits");
    editor.source->moveCursor(QTextCursor::End); editor.source->insertPlainText(" pending source");
    choose(editor.sourceLanguage,"French");
    require(!editor.pending() && editor.state.value("undo").toInt()==initialUndo.toInt()+1 && editor.state.value("items")==originalItems,"language choice lost pending source or changed lettering");
    editor.undoAction->trigger(); unchanged();
    require(editor.sourceLanguage->currentData()=="French" && editor.targetLanguage->currentData()=="Arabic","text undo reverted page language preferences");
    choose(editor.targetLanguage,"Thai"); editor.allLanguages->click();
    const auto history=editor.state.value("undo"), redo=editor.state.value("redo");
    editor.pages->setCurrentRow(1);
    require(editor.sourceLanguage->currentData()=="French" && editor.targetLanguage->currentData()=="Thai","Set for all omitted another page");
    editor.pages->setCurrentRow(0); unchanged();
    require(editor.state.value("undo")==history && editor.state.value("redo")==redo,"Set for all changed text history");
    const auto beforeInvalid=editor.state;
    require(!editor.send({{"action","languages"},{"source_lang","Japanese"},{"target_lang","invalid\nname"},{"all_pages",true}}),"invalid page language accepted"); --editor.failures;
    require(editor.state==beforeInvalid,"invalid language partially changed document");
    auto request=test.value("translation_request").toObject(); request.remove("source_lang"); request.remove("target_lang");
    const int failures=editor.failures;
    require(editor.send(request) && editor.state.value("busy").toBool(),"language stale test did not start translation");
    choose(editor.sourceLanguage,"Japanese");
    waitForProcessing(editor,"stale",failures); unchanged();
    require(editor.state.value("undo")==history && editor.state.value("redo")==redo,"stale translation changed history");
    editor.allLanguages->click(); unchanged();
    editor.pages->setCurrentRow(1);
    require(editor.sourceLanguage->currentData()=="Japanese" && editor.targetLanguage->currentData()=="Thai","final Set for all differs");
    editor.pages->setCurrentRow(0);
    QImage layoutProbe(editor.size(),QImage::Format_ARGB32); layoutProbe.fill(Qt::white); editor.render(&layoutProbe);
    const auto viewport=editor.view->viewport()->size(); const auto bounds=editor.scene->sceneRect();
    const double expectedFit=std::min((viewport.width()-4)/bounds.width(),(viewport.height()-4)/bounds.height());
    require(qAbs(editor.view->transform().m11()-expectedFit)<1e-10,"page navigation fitted a stale viewport size");
}
static void modelsSelfTest(Editor &editor,const QJsonObject &test) {
    auto require=[](bool condition,const char *message) {if(!condition)throw std::runtime_error(message);};
    auto *settings=editor.translationSettings;
    const auto before=editor.state;
    const auto viewport=editor.view->transform();
    const auto config=test.value("translation_request").toObject().value("config").toObject().value("config").toObject();
    settings->provider->setCurrentIndex(settings->provider->findData("Ollama"));
    settings->ollamaMode->setCurrentIndex(settings->ollamaMode->findData("remote"));
    settings->ollamaHost->setText(config.value("api_url").toString()); settings->ollamaKey->clear();
    settings->ollamaModel->setCurrentText("typed-fixture");
    auto wait=[&](const QString &expected) {
        QEventLoop loop; QTimer poll,timeout; timeout.setSingleShot(true);
        QObject::connect(&poll,&QTimer::timeout,&loop,[&]() {if(!settings->modelsBusy())loop.quit();});
        QObject::connect(&timeout,&QTimer::timeout,&loop,&QEventLoop::quit);
        poll.start(5); timeout.start(10000); loop.exec();
        require(!settings->modelsBusy(),"model request did not finish");
        require(editor.modelState.value("status")==expected,"model request terminal status differs");
        require(editor.state==before && editor.view->transform()==viewport,"model request changed project or canvas state");
    };
    settings->ollamaRefresh->click(); require(settings->modelsBusy(),"Refresh did not start model worker"); wait("ready");
    require(!QFileInfo(QFileInfo(test.value("save").toString()).dir().filePath("native-settings.ini")).exists(),"model refresh implicitly saved settings");
    require(settings->ollamaModel->currentText()=="typed-fixture" && editor.modelToolbar->currentText()=="typed-fixture","refresh lost typed model selection");
    require(settings->ollamaStatus->text().contains("vision") && settings->ollamaModel->findText("fixture:one")>=0,"model capabilities or catalog missing");
    editor.modelToolbar->setCurrentText("fixture:one");
    require(settings->ollamaModel->currentText()=="fixture:one" && settings->options().value("model_revision")=="fixture-digest-one","toolbar selection lost metadata or settings sync");
    settings->ollamaModel->setCurrentText("fixture-missing"); settings->ollamaRefresh->click(); wait("failed");
    require(settings->ollamaModel->currentText()=="fixture-missing" && !settings->ollamaStatus->text().contains("private-provider-body"),"failed refresh changed selection or exposed response body");
    settings->ollamaModel->setCurrentText("pull-fixture"); settings->ollamaPull->click(); wait("pulled");
    require(settings->ollamaModel->findText("pull-fixture")>=0 && editor.modelToolbar->currentText()=="pull-fixture","successful pull did not refresh/sync catalog");
    settings->ollamaModel->setCurrentText("slow-fixture"); settings->ollamaPull->click();
    QEventLoop progressLoop; QTimer progressPoll,progressTimeout; progressTimeout.setSingleShot(true);
    QObject::connect(&progressPoll,&QTimer::timeout,&progressLoop,[&]() {if(editor.modelState.value("completed").toInt()>0 || !settings->modelsBusy())progressLoop.quit();});
    QObject::connect(&progressTimeout,&QTimer::timeout,&progressLoop,&QEventLoop::quit);
    progressPoll.start(5); progressTimeout.start(10000); progressLoop.exec();
    require(settings->modelsBusy() && editor.modelState.value("completed").toInt()>0,"streamed pull progress never reached UI");
    settings->ollamaModel->setCurrentText("after-cancel");
    require(settings->modelsBusy() && !settings->ollamaRefresh->isEnabled(),"model edit released active worker before cancellation completed");
    wait("cancelled");
    require(settings->ollamaModel->currentText()=="after-cancel" && !settings->ollamaStatus->text().contains("private-provider-body"),"cancel lost edited model or exposed progress body");
    settings->ollamaRefresh->click(); wait("ready");
    require(settings->ollamaModel->currentText()=="after-cancel","refresh recovery replaced typed model");
    editor.source->setFocus(Qt::OtherFocusReason);
    QInputMethodEvent preedit(QString::fromUtf8("กำลังพิมพ์"),{}); QApplication::sendEvent(editor.source,&preedit);
    const auto source=editor.source->toPlainText();
    editor.modelToolbar->setCurrentText("fixture:two");
    require(editor.source->composing && editor.source->toPlainText()==source && editor.state==before,"model selection changed pending source input");
    QInputMethodEvent clear; QApplication::sendEvent(editor.source,&clear);
    require(!editor.source->composing,"model test could not clear synthetic source composition");
    require(editor.modelToolbar->isVisible() && editor.modelToolbar->parentWidget()->objectName()=="workspaceHeader","model selector outside original workspace header");
    editor.settingsDialog->setAttribute(Qt::WA_DontShowOnScreen,true);
    QString dialogError;
    QTimer::singleShot(0,[&]() {
        try {
            auto *categories=editor.settingsDialog->findChild<QListWidget *>("settingsCategories");
            require(categories,"Settings categories missing"); categories->setCurrentRow(1);
            auto *scroll=qobject_cast<QScrollArea *>(settings->llmPage->parentWidget()->parentWidget());
            require(scroll,"LLMs model controls lack scrolling");
            scroll->ensureWidgetVisible(settings->ollamaRefresh,0,0); QApplication::processEvents();
            require(settings->ollamaRefresh->isVisible() && scroll->viewport()->rect().contains(settings->ollamaRefresh->mapTo(scroll->viewport(),settings->ollamaRefresh->rect().center())),"model refresh control inaccessible through Settings");
            require(editor.settingsDialog->grab().save(QFileInfo(test.value("save").toString()).dir().filePath("settings-models.png")),"model settings screenshot failed");
            categories->setCurrentRow(0);
        } catch(const std::exception &error) {dialogError=QString::fromUtf8(error.what());}
        editor.settingsDialog->reject();
    });
    editor.settingsAction->trigger(); require(dialogError.isEmpty(),dialogError.toUtf8().constData());
    require(editor.state==before,"opening model Settings changed document");
}
static void searchSelfTest(Editor &editor) {
    auto require=[](bool condition,const char *message) {if(!condition)throw std::runtime_error(message);};
    require(editor.pages->count()==2 && editor.state.value("regions").toArray().size()==4,"search fixture structure changed");
    const auto originalRegions=editor.state.value("regions"), originalItems=editor.state.value("items");
    const int originalUndo=editor.state.value("undo").toInt();
    editor.tabs->setCurrentIndex(2);
    editor.searchScope->setCurrentIndex(editor.searchScope->findData("story"));
    editor.searchField->setCurrentIndex(editor.searchField->findData("source"));
    editor.searchFind->setText("Hello");editor.querySearch();
    require(editor.searchTree->topLevelItemCount()==10 && editor.state.value("undo").toInt()==originalUndo,"search did not count source occurrences across pages without mutation");
    editor.searchScope->setCurrentIndex(editor.searchScope->findData("page"));editor.querySearch();
    require(editor.searchTree->topLevelItemCount()==5,"current-page search included another page");
    editor.searchField->setCurrentIndex(editor.searchField->findData("both"));editor.querySearch();
    require(editor.searchTree->topLevelItemCount()==10,"both-field search did not include source and translation");
    editor.searchScope->setCurrentIndex(editor.searchScope->findData("story"));editor.querySearch();
    require(editor.searchTree->topLevelItemCount()==20,"both-field search did not include every page");
    editor.searchField->setCurrentIndex(editor.searchField->findData("source"));editor.querySearch();
    editor.navigateSearch(9);
    require(editor.pages->currentRow()==1 && editor.selectedRegion==1 && editor.source->textCursor().selectedText()=="hello","cross-page source occurrence navigation failed");
    editor.navigateSearch(0);editor.querySearch();
    editor.searchReplacement->setText("Hi");editor.searchReplaceOne->click();
    require(editor.state.value("regions").toArray()[0].toObject().value("text")==QString::fromUtf8("Hi Hello 😀 Hello"),"replace-one did not replace only first source occurrence");
    require(editor.state.value("items")==originalItems,"source replacement changed lettering");
    editor.undoAction->trigger();editor.redoAction->trigger();editor.undoAction->trigger();editor.querySearch();
    require(editor.state.value("regions")==originalRegions && editor.state.value("items")==originalItems,"source replace undo did not restore exact document");
    editor.searchField->setCurrentIndex(editor.searchField->findData("translation"));editor.querySearch();
    editor.navigateSearch(2);
    require(editor.text->textCursor().selectedText()=="Hello" && editor.text->textCursor().selectionStart()==15,"rendered occurrence navigation used a codepoint offset after emoji");
    editor.searchTree->setCurrentItem(editor.searchTree->topLevelItem(1));
    editor.navigateSearch(1);editor.searchReplacement->setText("Bye");editor.searchReplaceOne->click();
    require(editor.state.value("regions").toArray()[0].toObject().value("translation")==QString::fromUtf8("Hello Bye 😀 Hello"),"target replace-one did not select the second occurrence");
    QTextDocument rich;rich.setHtml(editor.state.value("items").toArray()[0].toObject().value("text").toString());
    QTextCursor italic(&rich);italic.setPosition(6);italic.setPosition(7,QTextCursor::KeepAnchor);
    require(italic.charFormat().fontItalic(),"replacement lost the first matched character's italic format");
    editor.undoAction->trigger();editor.querySearch();
    require(editor.state.value("regions")==originalRegions && editor.state.value("items")==originalItems,"target replace undo did not restore exact HTML and outlines");
    editor.searchRegex->setChecked(true);editor.searchFind->setText("[");editor.querySearch();
    require(editor.searchState.value("status")=="error" && !editor.searchSummaryLabel->text().isEmpty() && editor.searchTree->topLevelItemCount()==0,"invalid regex was silently treated as no matches");
    editor.searchFind->setText("\\b");editor.querySearch();
    require(editor.searchState.value("status")=="ready" && editor.searchTree->topLevelItemCount()==0,"zero-length search matches were not skipped");
    editor.searchCase->setChecked(true);editor.searchFind->setText("(H)(ello)");editor.querySearch();
    require(editor.searchTree->topLevelItemCount()==6,"regex search did not respect case or occurrence counts");
    const auto oldGeneration=editor.searchState.value("generation");
    editor.selectRegion(1);editor.source->setPlainText("Unrelated draft");require(editor.commit(),"search pending source commit failed");
    const auto manuallyEdited=editor.state.value("regions");
    editor.send({{"action","search_replace_all"},{"generation",oldGeneration},{"replacement","bad"}});
    require(editor.searchState.value("status")=="error" && editor.state.value("regions")==manuallyEdited,"stale search result overwrote manual text");
    editor.undoAction->trigger();editor.querySearch();
    editor.searchReplacement->setText("$1i");editor.searchReplaceAll->click();
    require(editor.state.value("undo").toInt()==originalUndo+1,"cross-page Replace All was not one undo command");
    const auto firstRegions=editor.state.value("regions"), firstItems=editor.state.value("items");
    require(firstRegions.toArray()[0].toObject().value("translation")==QString::fromUtf8("Hi Hi 😀 Hi"),"regex capture replacement failed");
    editor.pages->setCurrentRow(1);
    require(editor.state.value("regions").toArray()[0].toObject().value("translation")==QString::fromUtf8("Hi Hi 😀 Hi"),"Replace All missed another page");
    editor.undoAction->trigger();
    require(editor.state.value("regions")==originalRegions && editor.state.value("items")==originalItems,"cross-page undo did not restore first page");
    editor.pages->setCurrentRow(1);
    require(editor.state.value("regions").toArray()[0].toObject().value("translation")==QString::fromUtf8("Hello Hello 😀 Hello"),"cross-page undo missed second page");
    editor.redoAction->trigger();
    require(editor.state.value("regions")==firstRegions && editor.state.value("items")==firstItems,"cross-page redo changed the prepared HTML or first page");
    editor.pages->setCurrentRow(1);
    require(editor.state.value("regions").toArray()[0].toObject().value("translation")==QString::fromUtf8("Hi Hi 😀 Hi"),"cross-page redo missed second page");
    editor.pages->setCurrentRow(0);editor.searchTimer->stop();
}
static void correctionSelfTest(Editor &editor,const QJsonObject &test) {
    auto require=[](bool condition,const char *message) {if(!condition)throw std::runtime_error(message);};
    require(editor.objects->count()==3,"Correction fixture requires three rendered text objects");
    const auto originalStory=editor.state.value("story");
    const auto configuration=test.value("translation_request").toObject().value("config").toObject().value("config").toObject();
    auto *settings=editor.translationSettings;
    settings->provider->setCurrentIndex(settings->provider->findData("Custom"));
    settings->customUrl->setText(configuration.value("api_url").toString());
    settings->customKey->clear();settings->customModel->setText("fixture-note");
    auto select=[&](const QString &id) {editor.objects->setCurrentItem(editor.object(id));editor.select(id);};
    auto edit=[&](const QString &plain) {editor.text->setPlainText(plain);editor.apply->click();require(!editor.pending(),"Correction manual Apply left a draft");};
    select("block-2");require(!editor.rememberCorrection->isEnabled(),"Explicit empty generated baseline was eligible");
    select("block-1");require(!editor.rememberCorrection->isEnabled(),"Legacy text was eligible before a manual correction");
    select("block-0");
    edit("AI baseline greeting  \n");
    require(!editor.rememberCorrection->isEnabled(),"Whitespace-only generated difference was eligible");
    editor.undoAction->trigger();
    edit(QString::fromUtf8("คำแปลที่แก้แล้ว"));
    require(editor.rememberCorrection->isEnabled(),"Applied AI correction was not eligible");
    select("block-1");edit(QString::fromUtf8("คำแปลเดิมที่แก้แล้ว"));
    require(editor.rememberCorrection->isEnabled(),"Applied legacy correction was not eligible");
    select("block-0");
    const auto correctedRegions=editor.state.value("regions"),correctedItems=editor.state.value("items");
    auto unchangedPage=[&]() {require(editor.state.value("regions")==correctedRegions && editor.state.value("items")==correctedItems,"Remember correction changed source, translation or lettering");};
    const int failures=editor.failures;
    auto start=[&]() {
        require(editor.rememberCorrection->isEnabled(),"Remember correction action disabled while idle");
        editor.rememberCorrection->click();
        require(editor.state.value("busy").toBool() && !editor.rememberCorrection->isEnabled(),"Correction request did not enter busy state");
    };
    // Drive the real queued modal; every callback failure closes it before leaving the event loop.
    auto review=[&](const QString &model,const std::function<void(QDialog *)> &inspect) {
        settings->customModel->setText(model);
        QEventLoop loop;QTimer watcher,deadline;bool handled=false,timedOut=false;QString error;
        watcher.setInterval(20);deadline.setSingleShot(true);
        QObject::connect(&watcher,&QTimer::timeout,&loop,[&]() {
            auto *dialog=editor.findChild<QDialog *>("correctionReviewDialog");
            if(dialog && dialog->isVisible() && !handled) {
                handled=true;
                try {inspect(dialog);} catch(const std::exception &e) {error=QString::fromUtf8(e.what());dialog->reject();}
            }
            if(handled && !editor.correctionReviewOpen && !editor.state.value("busy").toBool())loop.quit();
        });
        QObject::connect(&deadline,&QTimer::timeout,&loop,[&]() {
            timedOut=true;
            if(auto *dialog=editor.findChild<QDialog *>("correctionReviewDialog"))dialog->reject();
            editor.send({{"action","cancel"}});loop.quit();
        });
        start();watcher.start();deadline.start(60000);loop.exec();
        require(!timedOut,"Correction reviewer timed out");
        if(!error.isEmpty())throw std::runtime_error(error.toStdString());
        require(handled && !editor.correctionReviewOpen,"Correction reviewer was not closed");
        require(editor.failures==failures,"Correction reviewer callback failed");
        require(editor.state.value("correction").toObject().value("review").toObject().isEmpty(),"Closed correction review retained a proposal");
    };
    review("fixture-note",[&](QDialog *dialog) {
        require(editor.state.value("story")==originalStory,"Suggestion changed Story before Save");
        auto *draft=dialog->findChild<QPlainTextEdit *>("correctionDraft");
        require(draft && !draft->isReadOnly() && !draft->toPlainText().isEmpty(),"Correction draft is not editable");
        draft->setPlainText("Cancelled guideline must not persist.");
        require(dialog->grab().save(QFileInfo(test.value("save").toString()).dir().filePath("correction-review.png")),"Correction reviewer screenshot failed");
        dialog->reject();
    });
    require(editor.state.value("story")==originalStory,"Cancelled reviewer partially changed Story");unchangedPage();
    settings->customModel->setText("fixture-fail");start();waitForProcessing(editor,"failed",failures);
    require(editor.state.value("story")==originalStory,"Failed correction partially changed Story");unchangedPage();
    settings->customModel->setText("fixture-note");start();editor.cancelAction->trigger();waitForProcessing(editor,"cancelled",failures);
    require(editor.state.value("story")==originalStory,"Cancelled correction request changed Story");unchangedPage();
    start();editor.source->setPlainText("Changed source while suggestion is running.");editor.apply->click();
    bool unexpectedReview=false;QTimer staleGuard;staleGuard.setInterval(20);
    QObject::connect(&staleGuard,&QTimer::timeout,&editor,[&]() {
        if(auto *dialog=editor.findChild<QDialog *>("correctionReviewDialog")) {unexpectedReview=true;dialog->reject();}
    });
    staleGuard.start();waitForProcessing(editor,"stale",failures);staleGuard.stop();
    require(!unexpectedReview && editor.state.value("story")==originalStory
        && editor.state.value("correction").toObject().value("review").toObject().isEmpty(),"Inflight stale correction published a proposal or changed Story");
    editor.undoAction->trigger();unchangedPage();
    // Invalidate each review through the actual editable application state before pressing Save.
    for(const auto &reason:{"source","story","selection"}) {
        select("block-0");
        review("fixture-note",[&](QDialog *dialog) {
            if(QString(reason)=="source") {editor.source->setPlainText("Changed source during review.");editor.apply->click();}
            else if(QString(reason)=="story") {editor.storyNotes->setPlainText("Changed Story during review.");editor.storyApply->click();}
            else if(QString(reason)=="selection")select("block-1");
            const auto before=editor.state.value("story");
            dialog->findChild<QPushButton *>("correctionSave")->click();
            require(editor.state.value("story")==before,"Stale correction review changed Story");
            require(dialog->result()!=QDialog::Accepted,"Stale correction review was accepted");
        });
        if(QString(reason)=="source" || QString(reason)=="story")editor.undoAction->trigger();
        require(editor.state.value("story")==originalStory,"Stale reviewer lost initial Story");unchangedPage();
    }
    select("block-0");
    const QString note="Use the reviewed correction consistently.";
    const int history=editor.state.value("undo").toInt();
    review("fixture-note",[&](QDialog *dialog) {
        require(editor.state.value("story")==originalStory,"Suggestion changed Story before explicit Save");
        const auto target=editor.state.value("correction").toObject().value("review").toObject().value("target").toObject();
        require(target.value("before").toString()=="AI baseline greeting","AI correction lost generated baseline");
        dialog->findChild<QPlainTextEdit *>("correctionDraft")->setPlainText(note);
        dialog->findChild<QPushButton *>("correctionSave")->click();
        require(dialog->result()==QDialog::Accepted,"Edited note was not saved");
    });
    const auto withNote=editor.state.value("story");
    require(withNote.toObject().value("notes").toString()==originalStory.toObject().value("notes").toString()+"\n\n"+note
        && editor.state.value("undo").toInt()==history+1,"Saved note was not one Story mutation");unchangedPage();
    editor.undoAction->trigger();require(editor.state.value("story")==originalStory,"Correction note undo differs");unchangedPage();
    editor.redoAction->trigger();require(editor.state.value("story")==withNote,"Correction note redo differs");unchangedPage();
    select("block-1");
    const QString glossary="hero -> champion # reviewed correction";
    review("fixture-glossary",[&](QDialog *dialog) {
        const auto target=editor.state.value("correction").toObject().value("review").toObject().value("target").toObject();
        require(target.value("before").toString()==QString::fromUtf8("คำแปลเดิม"),"Legacy correction lost first manual baseline");
        auto *draft=dialog->findChild<QPlainTextEdit *>("correctionDraft");
        auto *destination=dialog->findChild<QComboBox *>("correctionDestination");
        auto *save=dialog->findChild<QPushButton *>("correctionSave");
        require(destination->currentData().toString()=="glossary","Glossary suggestion destination differs");
        draft->setPlainText("HELLO -> duplicate");save->click();
        require(editor.failures==failures+1 && dialog->isVisible() && draft->toPlainText()=="HELLO -> duplicate"
            && editor.state.value("story")==withNote,"Invalid combined glossary closed reviewer, lost draft or changed Story");
        --editor.failures;
        require(dialog->grab().save(QFileInfo(test.value("save").toString()).dir().filePath("correction-review-invalid.png")),"Invalid correction reviewer screenshot failed");
        draft->setPlainText(glossary);save->click();
        require(dialog->result()==QDialog::Accepted,"Edited glossary was not saved");
    });
    const auto accepted=editor.state.value("story");
    require(accepted.toObject().value("glossary").toString()==originalStory.toObject().value("glossary").toString()+"\n"+glossary
        && editor.state.value("undo").toInt()==history+2,"Saved glossary was not one Story mutation");unchangedPage();
    editor.undoAction->trigger();require(editor.state.value("story")==withNote,"Correction glossary undo differs");
    editor.redoAction->trigger();require(editor.state.value("story")==accepted,"Correction glossary redo differs");unchangedPage();
    // Reopening changes the project epoch and clears session-only legacy baselines.
    select("block-0");
    const auto checkpoint=QFileInfo(test.value("save").toString()).dir().filePath("correction-checkpoint.mxpr");
    require(editor.send({{"action","save"},{"path",checkpoint}}),"Correction checkpoint save failed");
    review("fixture-note",[&](QDialog *dialog) {
        require(editor.send({{"action","open"},{"path",checkpoint}}),"Correction checkpoint reopen failed");
        dialog->findChild<QPushButton *>("correctionSave")->click();
        require(dialog->result()!=QDialog::Accepted && editor.state.value("story")==accepted,"Prior-project correction was accepted");
    });
    unchangedPage();
    select("block-1");
    require(!editor.rememberCorrection->isEnabled()
        && editor.state.value("correction").toObject().value("targets").toObject().value("block-1").toObject().value("before").toString().isEmpty(),"Reopen retained session-only legacy correction baseline");
    select("block-0");
    auto *tabs=editor.findChild<QTabWidget *>("workspaceRightTabs");tabs->setCurrentIndex(4);
    require(tabs->widget(4)->grab().save(QFileInfo(test.value("save").toString()).dir().filePath("correction.png")),"Correction Story screenshot failed");
    tabs->setCurrentIndex(0);
}
static int chapterSelfTest(Editor &editor, const QJsonObject &test) {
    auto require=[](bool condition,const char *message) { if(!condition) throw std::runtime_error(message); };
    require(editor.pages->count()==0,"chapter must start with a new project");
    require(editor.send(test.value("import").toObject()),"chapter import failed");
    const int count=test.value("chapter_pages").toInt();
    require(count>0 && editor.pages->count()==count,"chapter import order/count failed");
    auto *settings=editor.translationSettings;
    const auto config=test.value("translation_request").toObject().value("config").toObject();
    const auto details=config.value("config").toObject();
    const bool live=test.value("translation_live").toBool();
    settings->provider->setCurrentIndex(settings->provider->findData(live?"Ollama":"Custom"));
    if(live) {
        require(details.value("model").toString()=="gemma4:31b-cloud","unauthorized chapter model");
        settings->ollamaMode->setCurrentIndex(settings->ollamaMode->findData(details.value("mode").toString()));
        settings->ollamaHost->setText(details.value("host").toString());
        settings->ollamaModel->setCurrentText("gemma4:31b-cloud");
        settings->ollamaKey->clear(); settings->ollamaTimeout->setValue(120);
    } else {
        settings->customUrl->setText(details.value("api_url").toString());
        settings->customModel->setText("fixture"); settings->customKey->clear();
    }
    settings->imageInput->setChecked(false);
    editor.ocrEngine->setCurrentIndex(editor.ocrEngine->findData("oneocr"));
    editor.cleaner->setCurrentIndex(editor.cleaner->findData("lama"));
    const auto useGpu=qEnvironmentVariable("MOXZK_USE_GPU").toLower();
    settings->useGpuCheck->setChecked(useGpu!="0" && useGpu!="false");
    editor.sourceLanguage->setCurrentIndex(editor.sourceLanguage->findData(test.value("chapter_source_lang").toString()));
    editor.targetLanguage->setCurrentIndex(editor.targetLanguage->findData(test.value("chapter_target_lang").toString()));
    editor.changeLanguages(true);
    if(!editor.storyAuto->isChecked()) editor.storyAuto->click();
    require(editor.storyAuto->isChecked(),"chapter automatic story disabled");
    const int failures=editor.failures;
    editor.runAllAction->trigger(); require(editor.state.value("busy").toBool(),"chapter Run All failed");
    QEventLoop loop; QTimer watcher,deadline,grace;
    bool timedOut=false; QString previous;
    watcher.setInterval(50); deadline.setSingleShot(true); grace.setSingleShot(true);
    QObject::connect(&watcher,&QTimer::timeout,&loop,[&]() {
        const auto batch=editor.state.value("batch").toObject();
        const auto progress=QString::fromUtf8(QJsonDocument(batch).toJson(QJsonDocument::Compact));
        if(progress!=previous) { fprintf(stderr,"CHAPTER_PROGRESS %s\n",progress.toUtf8().constData()); fflush(stderr); previous=progress; }
        if(!editor.state.value("busy").toBool()) loop.quit();
    });
    QObject::connect(&deadline,&QTimer::timeout,&loop,[&]() {timedOut=true;editor.cancelAction->trigger();grace.start(10000);});
    QObject::connect(&grace,&QTimer::timeout,&loop,&QEventLoop::quit);
    watcher.start(); deadline.start(live?7100000:580000); loop.exec();
    require(!timedOut && !editor.state.value("busy").toBool(),"chapter timed out; cancellation requested");
    require(editor.failures==failures,"chapter callback failed");
    require(editor.state.value("batch").isNull() && editor.state.value("status").toString().contains("Batch run complete"),"chapter batch stopped before completion");
    int manualOrdinal=-1;
    for(int ordinal=0;ordinal<count;++ordinal) {editor.pages->setCurrentRow(ordinal);if(editor.objects->count()>0){manualOrdinal=ordinal;break;}}
    require(manualOrdinal>=0,"chapter produced no editable text");
    editor.objects->setCurrentRow(0);
    const auto identity=editor.selectedId;
    const auto manual=editor.text->toPlainText()+QString::fromUtf8(" ทดสอบแก้ไขทั้งบท");
    editor.text->setPlainText(manual); editor.apply->click();
    require(!editor.pending() && editor.selectedPlain==manual,"chapter manual Apply failed");
    editor.undoAction->trigger(); editor.redoAction->trigger();
    require(editor.selectedId==identity && editor.selectedPlain==manual,"chapter manual Undo/Redo failed");
    const auto folder=QFileInfo(test.value("save").toString()).dir();
    QFile marker(folder.filePath("manual-edit.json"));
    require(marker.open(QIODevice::WriteOnly|QIODevice::NewOnly),"chapter manual evidence exists or unavailable");
    const auto bytes=QJsonDocument(QJsonObject{{"ordinal",manualOrdinal},{"object_id",identity},{"plain_text",manual}}).toJson();
    require(marker.write(bytes)==bytes.size() && marker.flush(),"chapter manual evidence write failed");
    QJsonArray ordinals; for(int ordinal=0;ordinal<count;++ordinal) ordinals.append(ordinal);
    require(editor.send({{"action","save"},{"path",test.value("save")}}),"chapter save failed");
    require(editor.send({{"action","export_zip"},{"path",folder.filePath("all-edited.zip")},{"pages",ordinals}}),"chapter edited ZIP failed");
    editor.pages->setCurrentRow(0);
    return manualOrdinal;
}
static void batchSelfTest(Editor &editor, const QJsonObject &test) {
    auto require = [](bool condition, const char *message) { if(!condition) throw std::runtime_error(message); };
    require(editor.pages->count() >= 2, "batch selftest requires at least 2 pages");
    require(editor.runAllAction && editor.runAllAction->isEnabled(), "Run All action disabled while idle");

    const auto configuration = test.value("translation_request").toObject().value("config").toObject().value("config").toObject();
    auto *settings = editor.translationSettings;
    settings->provider->setCurrentIndex(settings->provider->findData("Custom"));
    settings->customUrl->setText(configuration.value("api_url").toString());
    settings->customKey->clear();
    settings->customModel->setText("fixture");

    const int failures = editor.failures;

    editor.runAllAction->trigger();
    require(editor.state.value("busy").toBool() && editor.state.value("batch").isObject(), "Run All did not start batch");
    require(!editor.runAllAction->isEnabled(), "Run All remained enabled while running");
    require(editor.cancelAction->isEnabled(), "Cancel action disabled during batch");
    editor.cancelAction->trigger();
    waitForProcessing(editor, "cancelled", failures);
    require(editor.state.value("batch").isNull(), "Cancelled batch state was not cleared");
    require(editor.runAllAction->isEnabled(), "Run All did not re-enable after cancel");

    editor.runAllAction->trigger();
    require(editor.state.value("busy").toBool() && editor.state.value("batch").isObject(), "Run All restart failed");
    waitForProcessing(editor, "applied", failures);
    require(editor.state.value("batch").isNull(), "Completed batch state remained active");
    require(editor.state.value("status").toString().contains("Batch run complete"), "Batch completion message missing");
    require(editor.runAllAction->isEnabled(), "Run All did not re-enable after completion");
    editor.pages->setCurrentRow(0);

    const auto snapshot = test.value("save").toString();
    if (!snapshot.isEmpty()) {
        require(editor.grab().save(QFileInfo(snapshot).dir().filePath("batch.png")), "batch screenshot failed");
    }
}
static void canvasSelfTest(Editor &editor, const QJsonObject &test) {
    auto require = [](bool condition, const char *message) { if(!condition) throw std::runtime_error(message); };
    require(editor.pages->count() > 0, "canvas selftest requires open project");
    auto paintedScene = [&]() {
        QImage image(editor.scene->sceneRect().size().toSize(), QImage::Format_ARGB32);
        image.fill(Qt::transparent);
        QPainter painter(&image); editor.scene->render(&painter); painter.end();
        return image;
    };
    const auto beforeDraft = paintedScene();
    const auto draftItems = editor.state.value("items");
    const int draftUndo = editor.state.value("undo").toInt();
    editor.text->moveCursor(QTextCursor::End);
    editor.text->insertPlainText(QString::fromUtf8(" live preview ไทย"));
    QCoreApplication::processEvents();
    require(paintedScene() != beforeDraft, "sidebar typing did not update canvas before Apply or Save");
    require(editor.state.value("items") == draftItems && editor.state.value("undo").toInt() == draftUndo,
        "live preview committed document or split typing undo");
    editor.apply->click();
    require(editor.state.value("undo").toInt() == draftUndo + 1, "typing was not one committed undo step");
    editor.undoAction->trigger();
    require(editor.state.value("items") == draftItems, "preview undo did not restore original text");

    Proxy *targetProxy = nullptr;
    for (auto *item : editor.scene->items()) {
        if (auto *p = dynamic_cast<Proxy *>(item)) {
            targetProxy = p;
            break;
        }
    }
    require(targetProxy != nullptr, "missing text Proxy item on canvas");
    const QString targetId = targetProxy->id;

    QGraphicsSceneMouseEvent dblClick(QEvent::GraphicsSceneMouseDoubleClick);
    dblClick.setScenePos(targetProxy->sceneBoundingRect().center());
    dblClick.setButton(Qt::LeftButton);
    targetProxy->mouseDoubleClickEvent(&dblClick);
    require(editor.selectedId == targetId, "Proxy double-click did not select object");
    require(editor.focusWidget() == editor.text || editor.text->hasFocus(), "Proxy double-click did not focus text editor");

    const QPointF p0 = targetProxy->pos();
    const int undoBeforeMove = editor.state.value("undo").toInt();
    QGraphicsSceneMouseEvent pressEvent(QEvent::GraphicsSceneMousePress);
    pressEvent.setScenePos(targetProxy->sceneBoundingRect().center());
    pressEvent.setButton(Qt::LeftButton);
    targetProxy->mousePressEvent(&pressEvent);
    targetProxy->setPos(p0 + QPointF(15, 25));
    QGraphicsSceneMouseEvent releaseEvent(QEvent::GraphicsSceneMouseRelease);
    releaseEvent.setScenePos(targetProxy->sceneBoundingRect().center());
    releaseEvent.setButton(Qt::LeftButton);
    targetProxy->mouseReleaseEvent(&releaseEvent);
    QCoreApplication::processEvents();
    require(editor.state.value("undo").toInt() == undoBeforeMove + 1, "moving Proxy was not one undo step");
    editor.undoAction->trigger();
    require(editor.state.value("undo").toInt() == undoBeforeMove, "Proxy move undo failed");
    editor.redoAction->trigger();
    require(editor.state.value("undo").toInt() == undoBeforeMove + 1, "Proxy move redo failed");
    editor.undoAction->trigger();

    editor.text->setFocus();
    editor.text->moveCursor(QTextCursor::End);

    QInputMethodEvent thaiPreedit(QString::fromUtf8("กำลังพิมพ์"), {});
    QApplication::sendEvent(editor.text, &thaiPreedit);
    require(editor.text->composing, "Thai preedit not marked composing");
    QInputMethodEvent thaiCommit;
    thaiCommit.setCommitString(QString::fromUtf8(" ข้อความไทย"));
    QApplication::sendEvent(editor.text, &thaiCommit);
    require(!editor.text->composing, "Thai composition did not finish");

    QInputMethodEvent jaPreedit(QString::fromUtf8("にほんご"), {});
    QApplication::sendEvent(editor.text, &jaPreedit);
    require(editor.text->composing, "Japanese preedit not marked composing");
    QInputMethodEvent jaCommit;
    jaCommit.setCommitString(QString::fromUtf8(" 日本語テキスト"));
    QApplication::sendEvent(editor.text, &jaCommit);
    require(!editor.text->composing, "Japanese composition did not finish");

    QInputMethodEvent zhPreedit(QString::fromUtf8("zhongwen"), {});
    QApplication::sendEvent(editor.text, &zhPreedit);
    require(editor.text->composing, "Chinese preedit not marked composing");
    QInputMethodEvent zhCommit;
    zhCommit.setCommitString(QString::fromUtf8(" 中文测试"));
    QApplication::sendEvent(editor.text, &zhCommit);
    require(!editor.text->composing, "Chinese composition did not finish");

    editor.apply->click();
    require(editor.state.value("undo").toInt() == undoBeforeMove + 1, "multilingual IME text commit was not one undo step");
    editor.undoAction->trigger();
    require(editor.state.value("undo").toInt() == undoBeforeMove, "multilingual IME undo failed");
    editor.redoAction->trigger();
    editor.undoAction->trigger();

    require(editor.brushButton && editor.eraserButton && editor.repairButton, "Inpainting tool buttons missing");

    editor.brushButton->click();
    require(editor.currentDrawingTool == "brush", "Brush tool not active");
    const int initialStrokes = editor.strokeItems.size();
    auto *view = editor.view;
    const QPointF centerPt = view->viewport()->rect().center();
    const auto globalPt = [view](const QPointF &pt) { return view->viewport()->mapToGlobal(pt.toPoint()); };
    QMouseEvent press1(QEvent::MouseButtonPress, centerPt, globalPt(centerPt), Qt::LeftButton, Qt::LeftButton, Qt::NoModifier);
    QApplication::sendEvent(view->viewport(), &press1);
    QMouseEvent move1(QEvent::MouseMove, centerPt + QPointF(20, 20), globalPt(centerPt + QPointF(20, 20)), Qt::NoButton, Qt::LeftButton, Qt::NoModifier);
    QApplication::sendEvent(view->viewport(), &move1);
    QMouseEvent release1(QEvent::MouseButtonRelease, centerPt + QPointF(20, 20), globalPt(centerPt + QPointF(20, 20)), Qt::LeftButton, Qt::NoButton, Qt::NoModifier);
    QApplication::sendEvent(view->viewport(), &release1);
    require(editor.strokeItems.size() == initialStrokes + 1, "Brush did not create a stroke item");

    editor.repairButton->click();
    require(editor.currentDrawingTool == "repair", "Repair tool not active");
    QMouseEvent altClick(QEvent::MouseButtonPress, centerPt, globalPt(centerPt), Qt::LeftButton, Qt::LeftButton, Qt::AltModifier);
    QApplication::sendEvent(view->viewport(), &altClick);
    require(editor.repairColor.isValid(), "Repair eyedropper sampled invalid color");

    QMouseEvent press2(QEvent::MouseButtonPress, centerPt + QPointF(30, 30), globalPt(centerPt + QPointF(30, 30)), Qt::LeftButton, Qt::LeftButton, Qt::NoModifier);
    QApplication::sendEvent(view->viewport(), &press2);
    QMouseEvent move2(QEvent::MouseMove, centerPt + QPointF(40, 40), globalPt(centerPt + QPointF(40, 40)), Qt::NoButton, Qt::LeftButton, Qt::NoModifier);
    QApplication::sendEvent(view->viewport(), &move2);
    QMouseEvent release2(QEvent::MouseButtonRelease, centerPt + QPointF(40, 40), globalPt(centerPt + QPointF(40, 40)), Qt::LeftButton, Qt::NoButton, Qt::NoModifier);
    QApplication::sendEvent(view->viewport(), &release2);
    require(editor.strokeItems.size() == initialStrokes + 2, "Repair did not create a repair stroke");

    editor.eraserButton->click();
    require(editor.currentDrawingTool == "eraser", "Eraser tool not active");
    QMouseEvent erasePress(QEvent::MouseButtonPress, centerPt + QPointF(35, 35), globalPt(centerPt + QPointF(35, 35)), Qt::LeftButton, Qt::LeftButton, Qt::NoModifier);
    QApplication::sendEvent(view->viewport(), &erasePress);
    QMouseEvent eraseRelease(QEvent::MouseButtonRelease, centerPt + QPointF(35, 35), globalPt(centerPt + QPointF(35, 35)), Qt::LeftButton, Qt::NoButton, Qt::NoModifier);
    QApplication::sendEvent(view->viewport(), &eraseRelease);
    require(editor.strokeItems.size() == initialStrokes + 1, "Eraser did not remove the stroke");

    for (auto *stroke : editor.strokeItems) {
        if (stroke) {
            editor.scene->removeItem(stroke);
            delete stroke;
        }
    }
    editor.strokeItems.clear();
    require(editor.strokeItems.isEmpty(), "Strokes were not cleared");

    editor.eraserButton->click();
    editor.currentDrawingTool = "";

    const int fontId = QFontDatabase::addApplicationFont("C:/Windows/Fonts/tahoma.ttf");
    require(fontId != -1, "QFontDatabase failed to add font");
    const QStringList families = QFontDatabase::applicationFontFamilies(fontId);
    require(!families.isEmpty(), "Imported font has no families");

    const auto snapshot = test.value("save").toString();
    if (!snapshot.isEmpty()) {
        require(editor.grab().save(QFileInfo(snapshot).dir().filePath("canvas.png")), "canvas screenshot failed");
    }
}
static void storyIncrementalSelfTest(Editor &editor,const QJsonObject &test) {
    auto require=[](bool condition,const char *message) {if(!condition)throw std::runtime_error(message);};
    require(editor.pages->count()==10 && !editor.storyAuto->isChecked() && editor.storyAuto->isEnabled()
        && editor.storyMemory->toPlainText().isEmpty(),"Incremental fixture or saved false toggle changed");
    auto *tabs=editor.findChild<QTabWidget *>("workspaceRightTabs");tabs->setCurrentIndex(4);
    const auto configuration=test.value("translation_request").toObject().value("config").toObject().value("config").toObject();
    auto *settings=editor.translationSettings;
    settings->provider->setCurrentIndex(settings->provider->findData("Custom"));
    settings->customUrl->setText(configuration.value("api_url").toString());settings->customKey->clear();settings->customModel->setText("fixture");
    const int failures=editor.failures;
    const auto output=QFileInfo(test.value("save").toString()).dir();
    auto save=[&](const QString &name) {
        const int current=editor.pages->currentRow();editor.pages->setCurrentRow(0);
        require(editor.send({{"action","save"},{"path",output.filePath(name)}}),"Incremental checkpoint save failed");
        editor.pages->setCurrentRow(current);
    };
    auto start=[&]() {
        QString error;
        QTimer acceptDialog,deadline;acceptDialog.setSingleShot(true);deadline.setSingleShot(true);
        QObject::connect(&acceptDialog,&QTimer::timeout,&editor,[&]() {
            auto *dialog=qobject_cast<QDialog *>(QApplication::activeModalWidget());
            if(!dialog) {error="Full-page Translate dialog missing";return;}
            dialog->accept();
        });
        QObject::connect(&deadline,&QTimer::timeout,&editor,[&]() {
            error="Full-page Translate dialog timed out";
            if(auto *dialog=qobject_cast<QDialog *>(QApplication::activeModalWidget()))dialog->reject();
            for(auto *dialog:editor.findChildren<QDialog *>())dialog->reject();
        });
        acceptDialog.start(0);deadline.start(5000);editor.translateAction->trigger();
        acceptDialog.stop();deadline.stop();require(error.isEmpty(),error.toUtf8().constData());
        require(editor.state.value("busy").toBool() && !editor.storyAuto->isEnabled(),"Translation did not own busy state");
    };
    auto wait=[&](const QString &status) {waitForProcessing(editor,status,failures);};
    save("incremental-seed.mxpr");
    start();wait("applied");
    require(editor.storyMemory->toPlainText().isEmpty() && editor.state.value("undo").toInt()==0,"Saved false started automatic memory or changed protected text");
    editor.storyAuto->click();require(editor.storyAuto->isChecked() && editor.state.value("undo").toInt()==1,"Automatic toggle did not create one undo");
    editor.undoAction->trigger();require(!editor.storyAuto->isChecked(),"Automatic toggle undo failed");
    editor.redoAction->trigger();require(editor.storyAuto->isChecked(),"Automatic toggle redo failed");
    editor.pages->setCurrentRow(3);start();wait("applied");
    require(editor.storyMemory->toPlainText().isEmpty() && editor.state.value("undo").toInt()==1,"Three source pages triggered a checkpoint");
    editor.pages->setCurrentRow(9);
    auto selected=test.value("translation_request").toObject();auto options=settings->options();options.insert("selected_ids",QJsonArray{"block-0"});selected.insert("options",options);
    require(editor.send(selected),"Selected noop did not start");wait("applied");
    require(editor.storyMemory->toPlainText().isEmpty() && editor.state.value("undo").toInt()==1,"Selected block translation triggered automatic memory");
    editor.pages->setCurrentRow(4);const auto initialRegions=editor.state.value("regions"),initialItems=editor.state.value("items");
    start();wait("applied");
    const auto firstMemory=editor.storyMemory->toPlainText();
    require(firstMemory.contains("[Page 5]") && !firstMemory.contains("[Page 6]") && editor.state.value("undo").toInt()==2
        && editor.state.value("detection_outcome").toObject().value("kind")=="story_checkpoint","Fourth source page did not commit first checkpoint");
    require(editor.state.value("regions")==initialRegions && editor.state.value("items")==initialItems,"Automatic facts changed protected translations or lettering");
    save("incremental-first.mxpr");
    start();wait("applied");require(editor.state.value("undo").toInt()==2 && editor.storyMemory->toPlainText()==firstMemory,"Current records were extracted again");
    editor.source->moveCursor(QTextCursor::End);editor.source->insertPlainText(" Edited source pending.");editor.apply->click();
    start();wait("applied");require(editor.state.value("undo").toInt()==3 && editor.storyMemory->toPlainText()==firstMemory,"One edited source triggered a partial checkpoint");
    editor.undoAction->trigger();require(editor.state.value("regions")==initialRegions && editor.state.value("items")==initialItems,"Source edit undo did not restore checkpoint fixture");
    editor.pages->setCurrentRow(9);const auto lastRegions=editor.state.value("regions"),lastItems=editor.state.value("items");
    auto reset=[&]() {
        require(editor.send({{"action","open"},{"path",output.filePath("incremental-seed.mxpr")}}),"Incremental seed reopen failed");
        require(!editor.storyAuto->isChecked() && editor.storyMemory->toPlainText().isEmpty(),"Reopen lost saved false or kept generated state");
        editor.storyAuto->click();editor.pages->setCurrentRow(9);
    };
    reset();
    settings->customModel->setText("fixture-later-fail");start();wait("failed");
    require(editor.storyMemory->toPlainText()==firstMemory && editor.state.value("undo").toInt()==2
        && editor.statusBar()->currentMessage().contains("Translation kept"),"Later failed checkpoint lost earlier committed state");
    save("incremental-later-failed.mxpr");
    reset();settings->customModel->setText("fixture-cancel-later");start();
    QTimer cancelAfterFirst;cancelAfterFirst.setInterval(20);
    QObject::connect(&cancelAfterFirst,&QTimer::timeout,&editor,[&]() {
        if(editor.state.value("busy").toBool() && editor.storyMemory->toPlainText().contains("[Page 5]")
            && QFileInfo::exists(output.filePath("incremental-cancel-request.ready"))) {
            cancelAfterFirst.stop();editor.cancelAction->trigger();
        }
    });
    cancelAfterFirst.start();wait("cancelled");cancelAfterFirst.stop();
    require(editor.storyMemory->toPlainText()==firstMemory && editor.state.value("undo").toInt()==2,"Cancelled later checkpoint lost earlier state");
    save("incremental-cancelled.mxpr");
    settings->customModel->setText("fixture");start();
    QTimer editAfterRequest;editAfterRequest.setInterval(20);
    QObject::connect(&editAfterRequest,&QTimer::timeout,&editor,[&]() {
        if(editor.state.value("busy").toBool() && QFileInfo::exists(output.filePath("incremental-stale-request.ready"))) {
            editAfterRequest.stop();editor.source->moveCursor(QTextCursor::End);editor.source->insertPlainText(" Inflight source edit.");editor.apply->click();
        }
    });
    editAfterRequest.start();wait("stale");editAfterRequest.stop();
    require(editor.storyMemory->toPlainText()==firstMemory && editor.state.value("undo").toInt()==3,"Stale checkpoint changed generated memory");
    editor.undoAction->trigger();require(editor.state.value("regions")==lastRegions && editor.state.value("items")==lastItems,"Inflight edit undo did not restore protected page");
    start();wait("applied");
    require(editor.storyMemory->toPlainText().contains("[Page 9]") && !editor.storyMemory->toPlainText().contains("[Page 10]")
        && editor.state.value("undo").toInt()==3 && editor.storyAuto->isChecked(),"Second group or final pending tail differs");
    require(editor.state.value("regions")==lastRegions && editor.state.value("items")==lastItems,"Automatic chain modified source, translation or lettering");
    start();wait("applied");require(editor.state.value("undo").toInt()==3,"Pending tail was extracted without four pages");
    editor.pages->setCurrentRow(0);
    require(tabs->widget(4)->grab().save(output.filePath("story-incremental.png")),"Incremental Story screenshot failed");tabs->setCurrentIndex(0);
}
static void storyMemorySelfTest(Editor &editor,const QJsonObject &test) {
    auto require=[](bool condition,const char *message) {if(!condition)throw std::runtime_error(message);};
    require(editor.pages->count()==10 && editor.storyMemory->toPlainText().isEmpty(),"Story memory fixture structure changed");
    const auto originalStory=editor.state.value("story"),regions=editor.state.value("regions"),items=editor.state.value("items");
    auto *tabs=editor.findChild<QTabWidget *>("workspaceRightTabs");tabs->setCurrentIndex(4);
    const auto provider=test.value("translation_request").toObject().value("config").toObject();
    const auto configuration=provider.value("config").toObject();
    auto *settings=editor.translationSettings;
    settings->provider->setCurrentIndex(settings->provider->findData("Custom"));
    settings->customUrl->setText(configuration.value("api_url").toString());
    settings->customKey->clear();settings->customModel->setText("fixture");
    const int failures=editor.failures;
    auto start=[&]() {
        require(editor.storyRebuild->isEnabled(),"Story Rebuild action disabled while idle");
        editor.storyRebuild->click();
        require(editor.state.value("busy").toBool() && !editor.storyRebuild->isEnabled()
            && !editor.storyClear->isEnabled() && editor.cancelAction->isEnabled(),"Story rebuild did not enter owned busy state");
    };
    auto unchangedPage=[&]() {require(editor.state.value("regions")==regions && editor.state.value("items")==items,"Story memory modified source, translation or lettering");};
    start();waitForProcessing(editor,"applied",failures);unchangedPage();
    const auto accepted=editor.state.value("story");const auto memory=editor.storyMemory->toPlainText();
    require(!memory.isEmpty() && memory.contains("[Page 10]") && editor.state.value("undo").toInt()==1
        && editor.state.value("detection_outcome").toObject().value("count").toInt()==9,"Story rebuild did not publish nine source records as one command");
    editor.undoAction->trigger();require(editor.state.value("story")==originalStory && editor.storyMemory->toPlainText().isEmpty(),"Story rebuild undo lost original metadata");
    editor.redoAction->trigger();require(editor.state.value("story")==accepted && editor.storyMemory->toPlainText()==memory,"Story rebuild redo differs");
    editor.storyClear->click();require(editor.storyMemory->toPlainText().isEmpty() && editor.state.value("undo").toInt()==2,"Story clear did not join document history");
    editor.undoAction->trigger();require(editor.state.value("story")==accepted,"Story clear undo lost observations");
    editor.redoAction->trigger();require(editor.storyMemory->toPlainText().isEmpty(),"Story clear redo differs");
    editor.undoAction->trigger();require(editor.state.value("story")==accepted,"Story clear second undo differs");
    for(const auto &model:{"fixture-invalid","fixture-later-fail"}) {
        settings->customModel->setText(model);start();waitForProcessing(editor,"failed",failures);
        require(editor.state.value("story")==accepted && editor.state.value("undo").toInt()==1,"failed Story extraction partially changed prior memory");unchangedPage();
    }
    settings->customModel->setText("fixture");start();editor.cancelAction->trigger();waitForProcessing(editor,"cancelled",failures);
    require(editor.state.value("story")==accepted,"cancelled Story extraction changed prior memory");unchangedPage();
    start();editor.storyNotes->setPlainText(editor.storyNotes->toPlainText()+"\nA new confirmed source note while rebuilding.");editor.storyApply->click();
    const auto changedStory=editor.state.value("story");
    require(changedStory!=accepted && !editor.pending(),"inflight Story edit did not commit");
    waitForProcessing(editor,"stale",failures);require(editor.state.value("story")==changedStory,"stale Story extraction overwrote manual context");unchangedPage();
    editor.undoAction->trigger();require(editor.state.value("story")==accepted && editor.storyMemory->toPlainText()==memory,"undo after stale Story extraction lost accepted memory");
    require(tabs->widget(4)->grab().save(QFileInfo(test.value("save").toString()).dir().filePath("story-memory.png")),"Story memory screenshot failed");
    tabs->setCurrentIndex(0);
}
static void storySelfTest(Editor &editor,const QJsonObject &test) {
    auto require=[](bool condition,const char *message) {if(!condition)throw std::runtime_error(message);};
    const auto original=editor.state.value("story"),regions=editor.state.value("regions"),items=editor.state.value("items");
    const int undo=editor.state.value("undo").toInt(),revision=editor.state.value("revision").toInt();
    auto *tabs=editor.findChild<QTabWidget *>("workspaceRightTabs");
    tabs->setCurrentIndex(4);
    require(editor.storyRules->toPlainText()==original.toObject().value("rules").toString()
        && editor.storyGlossary->toPlainText()==original.toObject().value("glossary").toString()
        && editor.storyNotes->toPlainText()==original.toObject().value("notes").toString(),"Story context did not hydrate persisted metadata");
    editor.storyGlossary->setPlainText("hello -> one\nHELLO -> two");
    const int failures=editor.failures;
    editor.storyApply->click();
    require(editor.failures==failures+1 && editor.storyDirty && editor.state.value("revision").toInt()==revision
        && editor.state.value("story")==original,"invalid Story glossary changed document or lost draft");
    --editor.failures;
    const QString rules="Use concise Thai dialogue. Preserve speaker voice.";
    const QString glossary=QString::fromUtf8("hello -> สวัสดี # updated greeting");
    const QString notes="This is a synthetic greeting scene. Source-only confirmed note.";
    editor.storyRules->setPlainText(rules);editor.storyGlossary->setPlainText(glossary);editor.storyNotes->setPlainText(notes);
    require(editor.pending() && !editor.pollDetection().value("can_apply").toBool(),"Story draft did not block worker application");
    editor.storyApply->click();
    require(editor.failures==failures && !editor.storyDirty && editor.state.value("undo").toInt()==undo+1
        && editor.state.value("regions")==regions && editor.state.value("items")==items,"Story Apply changed page data or did not create one undo");
    const auto accepted=editor.state.value("story");
    require(accepted.toObject().value("rules").toString()==rules && accepted.toObject().value("glossary").toString()==glossary
        && accepted.toObject().value("notes").toString()==notes && accepted.toObject().value("term_count").toInt()==1,"Story Apply values/count differ");
    editor.undoAction->trigger();
    require(editor.state.value("story")==original && editor.storyRules->toPlainText()==original.toObject().value("rules").toString(),"Story undo did not restore metadata and widgets");
    editor.redoAction->trigger();
    require(editor.state.value("story")==accepted && editor.storyNotes->toPlainText()==notes,"Story redo did not restore metadata and widgets");
    editor.source->setPlainText("Synthetic pending source");
    editor.storyNotes->setPlainText(notes+"\nPending Story note.");
    editor.storyApply->click();
    require(!editor.pending() && editor.source->toPlainText()=="Synthetic pending source"
        && editor.state.value("regions")!=regions && editor.state.value("story")!=accepted,"Story Apply discarded paired content draft");
    editor.undoAction->trigger();editor.undoAction->trigger();
    require(editor.state.value("story")==accepted && editor.state.value("regions")==regions
        && editor.state.value("items")==items,"combined content and Story draft undo changed original page");
    const auto saved=QFileInfo(test.value("save").toString()).dir().filePath("story-only.mxpr");
    require(editor.send({{"action","save"},{"path",saved}}),"Story-only save failed");
    require(editor.send({{"action","open"},{"path",saved}}),"Story-only reopen failed");
    require(editor.state.value("story")==accepted && editor.state.value("undo").toInt()==0
        && editor.state.value("regions")==regions && editor.state.value("items")==items
        && editor.storyRules->toPlainText()==rules && editor.storyGlossary->toPlainText()==glossary
        && editor.storyNotes->toPlainText()==notes,"Story-only reopen lost metadata or changed page content");
    QInputMethodEvent preedit(QString::fromUtf8("กำลังพิมพ์"),{});QApplication::sendEvent(editor.storyNotes,&preedit);
    require(editor.storyNotes->composing && editor.pending() && !editor.pollDetection().value("can_apply").toBool(),"Story IME preedit did not block worker application");
    QInputMethodEvent cancel;QApplication::sendEvent(editor.storyNotes,&cancel);
    require(!editor.storyNotes->composing && editor.storyNotes->toPlainText()==notes && !editor.pending(),"Story IME preedit changed saved notes or left a false draft");
    require(tabs->widget(4)->grab().save(QFileInfo(test.value("save").toString()).dir().filePath("story.png")),"Story context screenshot failed");
    tabs->setCurrentIndex(0);
}
static void translationSelfTest(Editor &editor,const QJsonObject &test) {
    auto require=[](bool condition,const char *message) {if(!condition)throw std::runtime_error(message);};
    editor.show(); QApplication::processEvents();
    require(editor.objects->count()==1 && editor.state.value("regions").toArray().size()==4,"translation fixture structure changed");
    const auto originalRegions=editor.state.value("regions"), originalItems=editor.state.value("items");
    const auto beforeUndo=editor.state.value("undo").toInt();
    auto request=test.value("translation_request").toObject();
    const auto provider=request.value("config").toObject(), configuration=provider.value("config").toObject();
    auto *settings=editor.translationSettings;
    const auto providerName=provider.value("provider").toString();
    const auto providerId=providerName=="Gemini"?configuration.value("model").toString():providerName;
    settings->provider->setCurrentIndex(settings->provider->findData(providerId));
    settings->customUrl->setText(configuration.value("api_url").toString());
    settings->customModel->setText(configuration.value("model").toString());
    settings->customKey->clear(); settings->geminiKey->clear(); settings->ollamaKey->clear();
    settings->ollamaModel->setCurrentText(configuration.value("model").toString());
    settings->ollamaMode->setCurrentIndex(settings->ollamaMode->findData(configuration.value("mode").toString("local")));
    settings->ollamaHost->setText(configuration.value("host").toString("http://localhost:11434"));
    settings->imageInput->setChecked(test.value("images").toBool());
    settings->ollamaTimeout->setValue(configuration.value("timeout_seconds").toInt(300));
    if(test.value("settings").toBool()) {
        editor.settingsDialog->setAttribute(Qt::WA_DontShowOnScreen,true);
        settings->saveKeys->setChecked(true);
        settings->generalRules->setPlainText(QString::fromUtf8("Synthetic global preference: กระชับและเป็นธรรมชาติ"));
        settings->ollamaTemperature->setValue(0.75); settings->ollamaContext->setValue(4096);
        settings->ollamaMaxTokens->setValue(128); settings->ollamaTimeout->setValue(3600);
        settings->previousPages->setValue(7); settings->nextPages->setValue(2);
        QString settingsError;
        QTimer::singleShot(0,[&]() {
            try {
                auto *categories=editor.settingsDialog->findChild<QListWidget *>("settingsCategories");
                auto *save=editor.settingsDialog->findChild<QPushButton *>("settingsSave");
                require(categories && save,"settings navigation or Save button missing");
                categories->setCurrentRow(1);
                require(settings->llmPage->isVisible(),"LLMs settings page is inaccessible");
                require(editor.settingsDialog->grab().save(QFileInfo(test.value("save").toString()).dir().filePath("settings-llms.png")),"LLMs screenshot failed");
                categories->setCurrentRow(2);
                require(settings->credentialsPage->isVisible(),"Credentials settings page is inaccessible");
                require(editor.settingsDialog->grab().save(QFileInfo(test.value("save").toString()).dir().filePath("settings-credentials.png")),"Credentials screenshot failed");
                categories->setCurrentRow(3);
                require(settings->generalPage->isVisible(),"General settings page is inaccessible");
                require(editor.settingsDialog->grab().save(QFileInfo(test.value("save").toString()).dir().filePath("settings-general.png")),"General screenshot failed");
                categories->setCurrentRow(4);
                require(settings->saveExportPage->isVisible(),"Save & Export settings page is inaccessible");
                require(editor.settingsDialog->grab().save(QFileInfo(test.value("save").toString()).dir().filePath("settings-save-export.png")),"Save & Export screenshot failed");
                categories->setCurrentRow(5);
                require(settings->shortcutsPage->isVisible(),"Shortcuts settings page is inaccessible");
                require(editor.settingsDialog->grab().save(QFileInfo(test.value("save").toString()).dir().filePath("settings-shortcuts.png")),"Shortcuts screenshot failed");
                save->click(); categories->setCurrentRow(0);
            } catch(const std::exception &error) {settingsError=QString::fromUtf8(error.what());}
            editor.settingsDialog->reject();
        });
        editor.settingsAction->trigger();
        require(settingsError.isEmpty(),settingsError.toUtf8().constData());
        require(moxzk_editor_export_progress(0, 3) == 0, "export progress start failed");
        require(moxzk_editor_export_progress(1, 3) == 0, "export progress step failed");
        editor.simulateExportCancelAt = 2;
        require(moxzk_editor_export_progress(2, 3) == 1, "export cancellation simulation failed");
        editor.simulateExportCancelAt = -1;
        require(moxzk_editor_export_progress(3, 3) == 0, "export progress finish failed");
        TranslationSettings reopened(QFileInfo(test.value("save").toString()).dir().filePath("native-settings.ini"));
        require(reopened.config()==settings->config() && reopened.options()==settings->options()
            && reopened.ollamaContext->value()==4096 && reopened.ollamaMaxTokens->value()==128
            && reopened.ollamaTimeout->value()==3600 && reopened.ollamaTemperature->value()==0.75
            && reopened.languageCombo->currentText()=="English" && reopened.themeCombo->currentText()=="Dark"
            && reopened.detectorCombo->currentText()=="RT-DETR-v2" && reopened.useGpuCheck->isChecked()
            && reopened.hdStrategyCombo->currentText()=="Resize" && reopened.resizeLimitSpin->value()==960
            && reopened.cropMarginSpin->value()==512 && reopened.cropTriggerSpin->value()==512
            && !reopened.exportRawText->isChecked() && !reopened.exportTranslatedText->isChecked()
            && !reopened.exportInpaintedImage->isChecked() && !reopened.projectAutosaveEnabled->isChecked()
            && reopened.projectAutosaveInterval->value()==3
            && reopened.shortcutSaveProject->text()=="Ctrl+S" && reopened.shortcutSaveCurrentImage->text()=="Ctrl+E"
            && reopened.shortcutUndo->text()=="Ctrl+Z" && reopened.shortcutRedo->text()=="Ctrl+Y"
            && reopened.shortcutDeleteSelectedBox->text()=="Delete"
            && reopened.shortcutRestoreTextBlocks->text()=="Ctrl+Shift+R"
            && reopened.shortcutToggleBrushStrokes->text()=="Ctrl+D",
            "settings Save/reopen did not retain translation configuration");
    }
    request.insert("options",settings->options());
    QString dialogError;
    QTimer::singleShot(0,[&]() {
        auto *dialog=qobject_cast<QDialog *>(QApplication::activeModalWidget());
        if(!dialog) {dialogError="translation dialog did not become modal";return;}
        try {
            dialog->accept();
        } catch(const std::exception &error) {dialogError=QString::fromUtf8(error.what());dialog->reject();}
    });
    const int failures=editor.failures;
    editor.translateAction->trigger();
    require(dialogError.isEmpty(),dialogError.toUtf8().constData());
    require(editor.state.value("busy").toBool() && !editor.translateAction->isEnabled(),"translation dialog did not start owned worker");
    waitForProcessing(editor,"applied",failures);
    const auto translatedRegions=editor.state.value("regions"), translatedItems=editor.state.value("items");
    require(editor.state.value("detection_outcome").toObject().value("count").toInt()==2,"translation did not apply two eligible regions");
    require(translatedRegions.toArray()[2]==originalRegions.toArray()[2] && translatedRegions.toArray()[3]==originalRegions.toArray()[3],"translation replaced manual or legacy text");
    require(translatedItems!=originalItems && editor.state.value("undo").toInt()==beforeUndo+1,"translation lettering was not one undo step");
    auto preservedBefore=originalItems.toArray()[0].toObject(),preservedAfter=translatedItems.toArray()[0].toObject();
    for(const auto &name:{"text","selection_outlines","layout_overflow"}) {preservedBefore.remove(name);preservedAfter.remove(name);}
    require(preservedBefore==preservedAfter,"translation changed saved item style/geometry/identity");
    editor.undoAction->trigger();
    require(editor.state.value("regions")==originalRegions && editor.state.value("items")==originalItems,"translation undo did not restore exact document");
    editor.redoAction->trigger();
    require(editor.state.value("regions")==translatedRegions && editor.state.value("items")==translatedItems,"translation redo did not restore complete lettering");
    if(!test.value("translation_live").toBool()) {
        editor.undoAction->trigger();
        require(editor.send(request),"cached translation start failed");
        waitForProcessing(editor,"applied",failures);
        require(editor.state.value("regions")==translatedRegions && editor.state.value("items")==translatedItems && editor.state.value("undo").toInt()==beforeUndo+1,"cached translation did not rebind revised page");
        auto forced=request; auto forcedOptions=forced.value("options").toObject();
        forcedOptions.insert("force_retranslate",true); forced.insert("options",forcedOptions);
        auto bad=forced; auto badProvider=provider; auto badConfig=configuration; badConfig.insert("model","fixture-fail");badProvider.insert("config",badConfig);bad.insert("config",badProvider);
        require(editor.send(bad),"failed-provider test did not start");waitForProcessing(editor,"failed",failures);
        require(editor.state.value("regions")==translatedRegions && editor.state.value("items")==translatedItems,"provider failure partially changed document");
        require(editor.send(forced),"cancel translation did not start");editor.cancelAction->trigger();waitForProcessing(editor,"cancelled",failures);
        require(editor.state.value("regions")==translatedRegions && editor.state.value("items")==translatedItems,"cancelled translation changed document");
        require(editor.send(forced),"stale translation did not start");
        const auto priorStory=editor.state.value("story");
        if(test.value("story").toBool()) {
            editor.storyNotes->setPlainText(editor.storyNotes->toPlainText()+"\nNew source-only note while translation is running.");
            editor.storyApply->click();
            require(editor.state.value("story")!=priorStory && !editor.pending(),"inflight Story edit did not commit");
        } else {
            editor.text->setFocus(Qt::OtherFocusReason);
            auto replacing=editor.text->textCursor(); replacing.select(QTextCursor::Document);editor.text->setTextCursor(replacing);
            processingImeEdit(editor);
        }
        const auto manualRegions=editor.state.value("regions"),manualItems=editor.state.value("items");
        waitForProcessing(editor,"stale",failures);
        require(editor.state.value("regions")==manualRegions && editor.state.value("items")==manualItems,"stale translation overwrote IME/manual edit");
        editor.undoAction->trigger();
        require(editor.state.value("regions")==translatedRegions && editor.state.value("items")==translatedItems,"undo after stale translation lost prior draft");
        if(test.value("story").toBool()) require(editor.state.value("story")==priorStory,"undo after stale translation lost Story context");
    }
}
static void detectionSelfTest(Editor &editor,const QJsonObject &test) {
    auto require=[](bool condition,const char *message) { if(!condition) throw std::runtime_error(message); };
    require(editor.pages->count()==0 && editor.objects->count()==0,"detection selftest requires empty startup");
    require(!editor.detectAction->isEnabled() && !editor.cancelAction->isEnabled(),"empty detection controls enabled");
    require(editor.send(test.value("import").toObject()),"detection selftest import failed");
    require(editor.pages->count()==1 && editor.objects->count()==0 && editor.state.value("regions").toArray().isEmpty(),"detection import created unexpected objects");
    const int failures=editor.failures;
    auto start=[&]() {
        require(editor.detectAction->isEnabled(),"detect disabled while idle");
        editor.detectAction->trigger();
        require(editor.state.value("busy").toBool() && !editor.detectAction->isEnabled() && editor.cancelAction->isEnabled(),"detect did not enter busy state");
    };
    auto wait=[&](const QString &expected) { waitForProcessing(editor,expected,failures); };
    start(); wait("applied");
    const auto detected=editor.state.value("regions").toArray();
    require(!detected.isEmpty() && editor.state.value("detection_outcome").toObject().value("count").toInt()==detected.size(),"first detection produced no regions or count mismatch");
    require(editor.objects->count()==0,"detection created fake text objects");
    int overlays=0;
    for(auto *item:editor.scene->items()) if(auto *rect=dynamic_cast<QGraphicsRectItem *>(item)) {
        if(dynamic_cast<Proxy *>(rect)) continue;
        require(!(rect->flags() & QGraphicsItem::ItemIsSelectable) && rect->acceptedMouseButtons()==Qt::LeftButton && rect->pen().color()==QColor("#ffd43b") && rect->pen().style()==Qt::DashLine,"region overlay selection or style differs");
        ++overlays;
    }
    require(overlays==detected.size(),"detection overlay count differs");
    editor.undoAction->trigger();
    require(editor.state.value("regions").toArray().isEmpty(),"detection undo retained regions");
    editor.redoAction->trigger();
    require(editor.state.value("regions").toArray()==detected && editor.objects->count()==0,"detection redo changed regions or created text");
    start(); wait("applied");
    require(editor.state.value("detection_outcome").toObject().value("count").toInt()==0 && editor.state.value("regions").toArray()==detected,"repeat detection did not deduplicate");
    start(); editor.cancelAction->trigger(); wait("cancelled");
    require(editor.state.value("regions").toArray()==detected && editor.objects->count()==0,"cancel changed document objects");
    start(); editor.addTextAction->trigger();
    require(editor.objects->count()==1 && !editor.selectedId.isEmpty(),"busy manual creation failed");
    processingImeEdit(editor);
    const auto manual=editor.selected;
    const auto withManual=editor.state.value("regions").toArray();
    require(editor.pollDetection().value("can_apply").toBool(),"poll refused completed composition");
    wait("stale");
    require(editor.objects->count()==1 && editor.selected==manual && editor.state.value("regions").toArray()==withManual,"stale detection changed manual data");
}
static void ocrSelfTest(Editor &editor,const QJsonObject &test) {
    auto require=[](bool condition,const char *message) { if(!condition) throw std::runtime_error(message); };
    require(editor.pages->count()==0 && editor.objects->count()==0,"OCR selftest requires empty startup");
    require(!editor.ocrAction->isEnabled() && !editor.ocrEngine->isEnabled(),"empty OCR controls enabled");
    const QStringList engines{"manga","paddle-en","paddle-ja","paddle-ch","paddle-ko","paddle-latin","paddle-ru","oneocr"};
    require(editor.ocrEngine->count()==engines.size(),"OCR engine list differs");
    for(int i=0;i<engines.size();++i) require(editor.ocrEngine->itemData(i).toString()==engines[i],"OCR engine route differs");
    require(editor.send(test.value("import").toObject()),"OCR selftest import failed");
    require(editor.pages->count()==1 && editor.objects->count()==0 && !editor.ocrAction->isEnabled(),"OCR import created text or enabled OCR without regions");
    const int failures=editor.failures;
    editor.detectAction->trigger();
    require(editor.state.value("busy").toBool(),"OCR preparation did not start detection");
    waitForProcessing(editor,"applied",failures);
    const auto detected=editor.state.value("regions").toArray();
    require(!detected.isEmpty() && editor.objects->count()==0,"OCR preparation produced no regions or invented text objects");
    const auto engine=test.value("ocr_engine").toString("manga");
    require(editor.ocrEngine->findData(engine)>=0,"unknown selftest OCR engine");
    editor.ocrEngine->setCurrentIndex(editor.ocrEngine->findData(engine));
    auto start=[&]() {
        require(editor.ocrAction->isEnabled() && editor.ocrEngine->isEnabled(),"OCR controls disabled while idle");
        editor.ocrAction->trigger();
        require(editor.state.value("busy").toBool() && !editor.ocrAction->isEnabled() && !editor.ocrEngine->isEnabled() && !editor.detectAction->isEnabled() && editor.cancelAction->isEnabled(),"OCR did not enter busy state");
    };
    start(); editor.cancelAction->trigger(); waitForProcessing(editor,"cancelled",failures);
    require(editor.state.value("regions").toArray()==detected && editor.objects->count()==0,"cancelled OCR changed document");
    start(); editor.addTextAction->trigger();
    require(editor.objects->count()==1 && !editor.selectedId.isEmpty(),"manual creation during OCR failed");
    processingImeEdit(editor);
    const auto manual=editor.selected;
    const auto withManual=editor.state.value("regions").toArray();
    require(editor.pollDetection().value("can_apply").toBool(),"OCR poll refused completed composition");
    waitForProcessing(editor,"stale",failures);
    require(editor.objects->count()==1 && editor.selected==manual && editor.state.value("regions").toArray()==withManual,"stale OCR changed manual or source data");
    for(int i=0;i<detected.size();++i) require(withManual[i]==detected[i],"manual IME flow changed existing regions");
    start(); waitForProcessing(editor,"applied",failures);
    const auto recognized=editor.state.value("regions").toArray();
    bool hasSource=false;
    for(const auto &value:recognized) hasSource=hasSource || !value.toObject().value("text").toString().trimmed().isEmpty();
    if(recognized.size()!=withManual.size() || !hasSource || editor.objects->count()!=1 || editor.selected!=manual) {
        const auto diagnostic=QJsonDocument(QJsonObject{{"engine",engine},{"has_source",hasSource},{"regions",recognized},{"expected_regions",withManual},{"rendered_count",editor.objects->count()},{"selected",editor.selected},{"expected_selected",manual}}).toJson(QJsonDocument::Compact);
        fprintf(stderr,"OCR_SELFTEST_FAILURE %s\n",diagnostic.constData());
    }
    require(recognized.size()==withManual.size() && hasSource && editor.objects->count()==1 && editor.selected==manual,"OCR produced no source text or changed manual rendered text");
    editor.undoAction->trigger();
    require(editor.state.value("regions").toArray()==withManual && editor.selected==manual,"OCR undo did not restore every region exactly");
    editor.redoAction->trigger();
    require(editor.state.value("regions").toArray()==recognized && editor.selected==manual,"OCR redo did not restore complete result");
    const auto history=editor.state.value("undo");
    editor.ocrAction->trigger();
    if(editor.state.value("busy").toBool()) waitForProcessing(editor,"applied",failures);
    require(editor.state.value("regions").toArray()==recognized && editor.state.value("undo")==history && editor.selected==manual,"repeat OCR changed existing source/manual data or history");
}
static QImage pagePixmap(const Editor &editor) {
    QImage image;
    for(auto *item:editor.scene->items()) if(auto *pixmap=dynamic_cast<QGraphicsPixmapItem *>(item)) {
        if(!image.isNull()) throw std::runtime_error("clean selftest found multiple page pixmaps");
        image=pixmap->pixmap().toImage().convertToFormat(QImage::Format_RGBA8888);
    }
    if(image.isNull()) throw std::runtime_error("clean selftest found no page pixmap");
    return image;
}
static void cleanSelfTest(Editor &editor,const QJsonObject &test) {
    auto require=[](bool condition,const char *message) { if(!condition) throw std::runtime_error(message); };
    require(editor.pages->count()==1 && editor.objects->count()>0 && !editor.state.value("regions").toArray().isEmpty(),"clean selftest requires a preloaded translated project");
    require(editor.state.value("patch_count").isDouble(),"clean selftest requires patch count");
    require(editor.cleaner->count()==2 && editor.cleaner->itemText(0)=="LaMa" && editor.cleaner->itemData(0).toString()=="lama" && editor.cleaner->itemText(1)=="AOT" && editor.cleaner->itemData(1).toString()=="aot","cleaner routes differ");
    const auto engine=test.value("clean_engine").toString("lama");
    require(editor.cleaner->findData(engine)>=0,"unknown selftest cleaner");
    editor.cleaner->setCurrentIndex(editor.cleaner->findData(engine));
    const int failures=editor.failures;
    auto start=[&]() {
        require(editor.cleanAction->isEnabled() && editor.cleaner->isEnabled(),"clean controls disabled while idle");
        editor.cleanAction->trigger();
        require(editor.state.value("busy").toBool() && !editor.cleanAction->isEnabled() && !editor.cleaner->isEnabled() && !editor.ocrAction->isEnabled() && !editor.ocrEngine->isEnabled() && !editor.detectAction->isEnabled() && editor.cancelAction->isEnabled(),"clean did not enter busy state");
    };
    const auto initialRegions=editor.state.value("regions").toArray(), initialItems=editor.state.value("items").toArray();
    const auto initialPatches=editor.state.value("patch_count"), initialHistory=editor.state.value("undo");
    const auto initialPixels=pagePixmap(editor);
    start(); editor.cancelAction->trigger(); waitForProcessing(editor,"cancelled",failures);
    require(editor.state.value("regions").toArray()==initialRegions && editor.state.value("items").toArray()==initialItems && editor.state.value("patch_count")==initialPatches && editor.state.value("undo")==initialHistory && pagePixmap(editor)==initialPixels,"cancelled clean changed document, patches or pixels");
    start(); editor.addTextAction->trigger();
    require(editor.objects->count()==initialItems.size()+1 && !editor.selectedId.isEmpty(),"manual creation during cleaning failed");
    processingImeEdit(editor);
    const auto manual=editor.selected;
    const auto withManualRegions=editor.state.value("regions").toArray(), withManualItems=editor.state.value("items").toArray();
    const auto withManualPatches=editor.state.value("patch_count"), withManualHistory=editor.state.value("undo");
    const auto withManualPixels=pagePixmap(editor);
    require(editor.pollDetection().value("can_apply").toBool(),"clean poll refused completed composition");
    waitForProcessing(editor,"stale",failures);
    require(editor.selected==manual && editor.state.value("regions").toArray()==withManualRegions && editor.state.value("items").toArray()==withManualItems && editor.state.value("patch_count")==withManualPatches && editor.state.value("undo")==withManualHistory && pagePixmap(editor)==withManualPixels,"stale clean changed manual data, regions, patches or pixels");
    for(int i=0;i<initialRegions.size();++i) require(withManualRegions[i]==initialRegions[i],"manual IME flow changed existing clean regions");
    for(int i=0;i<initialItems.size();++i) require(withManualItems[i]==initialItems[i],"manual IME flow changed existing rendered text");
    start(); waitForProcessing(editor,"applied",failures);
    const auto cleanedPixels=pagePixmap(editor);
    const auto cleanedPatches=editor.state.value("patch_count"), cleanedHistory=editor.state.value("undo");
    require(cleanedPatches.toInt()>withManualPatches.toInt() && cleanedPixels!=withManualPixels,"clean produced no effective image patch");
    require(editor.selected==manual && editor.state.value("regions").toArray()==withManualRegions && editor.state.value("items").toArray()==withManualItems,"clean changed source, translation, manual HTML or styles");
    require(cleanedHistory.toInt()==withManualHistory.toInt()+1,"clean did not create one undo command");
    editor.undoAction->trigger();
    require(editor.state.value("regions").toArray()==withManualRegions && editor.state.value("items").toArray()==withManualItems && editor.state.value("patch_count")==withManualPatches && pagePixmap(editor)==withManualPixels,"clean undo did not restore complete prior document and pixels");
    editor.redoAction->trigger();
    require(editor.state.value("regions").toArray()==withManualRegions && editor.state.value("items").toArray()==withManualItems && editor.state.value("patch_count")==cleanedPatches && pagePixmap(editor)==cleanedPixels,"clean redo did not restore complete result");
}
static void contentSelfTest(Editor &editor) {
    auto require=[](bool condition,const char *message) { if(!condition) throw std::runtime_error(message); };
    const auto initialItems=editor.state.value("items").toArray(), initialRegions=editor.state.value("regions").toArray();
    require(editor.pages->count()==1 && initialItems.size()==1 && initialRegions.size()==4,"content selftest fixture differs");
    editor.objects->setCurrentRow(0);
    const auto id=editor.selectedId;
    const int linkedIndex=editor.selectedRegion;
    require(linkedIndex>=0 && editor.source->isEnabled(),"rendered source link missing");
    const auto linked=editor.regionAt(linkedIndex);
    require(linked.value("translation").toString()!=editor.text->toPlainText(),"content fixture requires differing canonical/rendered translation");
    auto exact=[&](const QJsonArray &items,const QJsonArray &regions,const char *message) {
        require(editor.state.value("items").toArray()==items && editor.state.value("regions").toArray()==regions,message);
    };
    const auto originalHistory=editor.state.value("undo");
    require(!editor.send({{"action","edit"},{"id",id},{"fields",QJsonObject{}},{"text",editor.selected.value("text")},{"plain_text","inconsistent translation"},{"selection_outlines",editor.outlines}}),"inconsistent HTML/plain translation accepted");
    --editor.failures;
    exact(initialItems,initialRegions,"invalid content edit changed document");
    require(editor.state.value("undo")==originalHistory,"invalid content edit changed history");
    const auto sourceOnly=QString::fromUtf8("ต้นฉบับ source-only <tag>& 😀");
    editor.source->setPlainText(sourceOnly); editor.apply->click();
    require(editor.selectedId==id && editor.state.value("items").toArray()==initialItems && editor.regionAt(linkedIndex).value("text").toString()==sourceOnly && editor.regionAt(linkedIndex).value("translation")==linked.value("translation"),"source-only edit changed exact rendered item or canonical translation");
    const auto sourceRegions=editor.state.value("regions").toArray();
    editor.undoAction->trigger(); exact(initialItems,initialRegions,"source-only undo differs");
    editor.redoAction->trigger(); exact(initialItems,sourceRegions,"source-only redo differs");
    const int history=editor.state.value("undo").toInt();
    editor.source->setPlainText(QString::fromUtf8("ต้นฉบับ combined 😀"));
    editor.text->moveCursor(QTextCursor::End); editor.text->insertPlainText(QString::fromUtf8(" combined แปล <tag>& 😀"));
    editor.apply->click();
    const auto combinedItems=editor.state.value("items").toArray(), combinedRegions=editor.state.value("regions").toArray();
    require(editor.state.value("undo").toInt()==history+1 && combinedItems!=initialItems && combinedRegions!=sourceRegions,"combined content did not create one command");
    editor.undoAction->trigger(); exact(initialItems,sourceRegions,"combined undo differs");
    editor.redoAction->trigger(); exact(combinedItems,combinedRegions,"combined redo differs");
    int orphan=-1;
    for(const auto &value:initialRegions) {
        const auto region=value.toObject(); const int index=region.value("index").toInt(-1);
        bool rendered=false;
        for(const auto &v:editor.state.value("text_region_links").toArray()) {
            const auto link=v.toObject();
            rendered=rendered || (link.value("index").isDouble() && link.value("index").toInt()==index);
        }
        if(index>=0 && !rendered && region.value("error").toString().isEmpty()) { orphan=index; break; }
    }
    require(orphan>=0,"content fixture requires orphan region");
    RegionOverlay *orphanOverlay=nullptr;
    for(auto *item:editor.scene->items()) if(auto *overlay=dynamic_cast<RegionOverlay *>(item)) if(overlay->index==orphan) orphanOverlay=overlay;
    require(orphanOverlay,"orphan region overlay missing");
    QGraphicsSceneMouseEvent press(QEvent::GraphicsSceneMousePress); press.setButton(Qt::LeftButton); press.setButtons(Qt::LeftButton);
    QGraphicsSceneMouseEvent release(QEvent::GraphicsSceneMouseRelease); release.setButton(Qt::LeftButton);
    editor.scene->sendEvent(orphanOverlay,&press); editor.scene->sendEvent(orphanOverlay,&release);
    QCoreApplication::processEvents();
    require(editor.selectedId.isEmpty() && editor.selectedRegion==orphan && editor.source->isEnabled() && !editor.typographyControls->isEnabled() && !editor.x->isEnabled(),"orphan region did not bind paired content only");
    const auto orphanSource=QString::fromUtf8("ต้นฉบับ orphan 😀"), orphanTranslation=QString::fromUtf8("คำแปล orphan <tag>& 😀");
    editor.source->setPlainText(orphanSource); editor.text->setPlainText(orphanTranslation); editor.apply->click();
    const auto orphanRegions=editor.state.value("regions").toArray();
    require(editor.objects->count()==1 && editor.state.value("items").toArray()==combinedItems && editor.regionAt(orphan).value("text").toString()==orphanSource && editor.regionAt(orphan).value("translation").toString()==orphanTranslation,"orphan content created rendered text or lost plain content");
    editor.undoAction->trigger(); exact(combinedItems,combinedRegions,"orphan content undo differs");
    require(editor.selectedRegion==orphan && editor.selectedId.isEmpty(),"orphan undo lost selection");
    editor.redoAction->trigger(); exact(combinedItems,orphanRegions,"orphan content redo differs");
    require(editor.selectedRegion==orphan && editor.selectedId.isEmpty(),"orphan redo lost selection");
    const auto beforeSource=editor.source->toPlainText();
    QInputMethodEvent preedit(QString::fromUtf8("กำลังพิมพ์"),{}); QApplication::sendEvent(editor.source,&preedit);
    require(editor.source->composing && editor.pending(),"source preedit not pending");
    const auto preeditState=editor.state;
    editor.send({{"action","poll"},{"can_apply",!editor.pending()}});
    require(editor.source->composing && editor.source->toPlainText()==beforeSource && editor.state.value("items")==preeditState.value("items") && editor.state.value("regions")==preeditState.value("regions"),"poll changed source preedit");
    const bool committed=editor.commit();
    if(editor.source->composing) {
        require(!committed && editor.source->toPlainText()==beforeSource,"source preedit commit lost pending input");
        exact(combinedItems,orphanRegions,"source preedit changed persistent content");
        QInputMethodEvent cancel; QApplication::sendEvent(editor.source,&cancel);
    } else require(committed,"source IME platform commit failed");
    require(!editor.source->composing,"source composition did not finish");
    editor.source->setPlainText(orphanSource);
    if(editor.pending()) require(editor.commit(),"source content final commit failed");
    exact(combinedItems,orphanRegions,"source IME final content differs");
}
extern "C" int moxzk_editor_run(const char *json,size_t length,const unsigned char *rgba,size_t rgbaLength,MoxzkEditorCallback callback,void *context,int hidden) noexcept {
    try {
        auto *app=qobject_cast<QApplication *>(QApplication::instance()); if(!app||!callback||activeEditor) return 2;
        const auto request=parse(json,length); const auto test=request.value("self_test").toObject();
        QString settingsPath;
        const bool legacyOneOcrSettingsTest=hidden && test.value("ocr_engine").toString()=="oneocr";
        if(hidden) {
            const auto saved=test.value("save").toString();
            if(saved.isEmpty()) throw std::runtime_error("hidden editor requires an isolated settings directory");
            settingsPath=QFileInfo(saved).dir().filePath("native-settings.ini");
            if(legacyOneOcrSettingsTest) {
                QSettings fixture(settingsPath,QSettings::IniFormat);
                fixture.setValue("tools/ocr","Windows OneOCR");
                fixture.setValue("tools/inpainter","AOT");
                fixture.setValue("future/preserved","unchanged");
                fixture.sync();
                if(fixture.status()!=QSettings::NoError) throw std::runtime_error("legacy tool fixture save failed");
            }
        }
        Editor editor(callback,context,settingsPath);
        if(legacyOneOcrSettingsTest && (editor.ocrEngine->currentData().toString()!="oneocr" || editor.cleaner->currentData().toString()!="aot"))
            throw std::runtime_error("legacy OneOCR/AOT settings were not restored at startup");
        if(legacyOneOcrSettingsTest) {
            auto *save=editor.settingsDialog->findChild<QPushButton *>("settingsSave");
            if(!save) throw std::runtime_error("settings Save button missing");
            save->click();
            QSettings reloaded(settingsPath,QSettings::IniFormat);
            if(reloaded.value("tools/native_ocr_route").toString()!="oneocr" || reloaded.value("tools/ocr").toString()!="Windows OneOCR" || reloaded.value("tools/inpainter").toString()!="AOT" || reloaded.value("future/preserved").toString()!="unchanged")
                throw std::runtime_error("tool settings save lost native route, legacy values or unknown metadata");
            QComboBox restoredOcr, restoredCleaner;
            for(int i=0;i<editor.ocrEngine->count();++i) restoredOcr.addItem(editor.ocrEngine->itemText(i),editor.ocrEngine->itemData(i));
            for(int i=0;i<editor.cleaner->count();++i) restoredCleaner.addItem(editor.cleaner->itemText(i),editor.cleaner->itemData(i));
            restoreProcessingTools(&restoredOcr,&restoredCleaner,&reloaded);
            if(restoredOcr.currentData().toString()!="oneocr" || restoredCleaner.currentData().toString()!="aot")
                throw std::runtime_error("saved tool settings did not survive fresh controls");
            fprintf(stderr,"TOOL_SETTINGS_SELFTEST legacy OneOCR/AOT startup and saved native reload verified\n");
        }
        activeEditor=&editor; editor.updatePage(request,rgba,rgbaLength);
        if(hidden) editor.setAttribute(Qt::WA_DontShowOnScreen,true);
        editor.show();
        editor.view->fitInView(editor.scene->sceneRect(),Qt::KeepAspectRatio);
        if(hidden) {
            layoutSelfTest(editor);
            int chapterSelectedOrdinal=0;
            if(test.value("settings").toBool()) {
                moxzk::credentials::selfTest();
                editor.translationSettings->selfTest();
            }
            if(test.value("models").toBool()) {
                editor.translationSettings->selfTest();
                modelsSelfTest(editor,test);
            }
            if(test.value("chapter").toBool()) {
                chapterSelectedOrdinal=chapterSelfTest(editor,test);
            } else if(test.value("canvas").toBool()) {
                canvasSelfTest(editor,test);
            } else if(test.value("batch").toBool()) {
                batchSelfTest(editor,test);
            } else if(test.value("story_incremental").toBool()) {
                storyIncrementalSelfTest(editor,test);
            } else if(test.value("correction").toBool()) {
                correctionSelfTest(editor,test);
            } else if(test.value("story_memory").toBool()) {
                storyMemorySelfTest(editor,test);
            } else if(test.value("search").toBool()) {
                searchSelfTest(editor);
            } else if(test.value("languages").toBool()) {
                languageSelfTest(editor,test);
            } else if(test.value("translation").toBool()) {
                if(test.value("story").toBool()) storySelfTest(editor,test);
                translationSelfTest(editor,test);
            } else if(test.value("content").toBool()) {
                contentSelfTest(editor);
            } else if(test.value("clean").toBool()) {
                cleanSelfTest(editor,test);
            } else if(test.value("ocr").toBool()) {
                ocrSelfTest(editor,test);
            } else if(test.value("detection").toBool()) {
                detectionSelfTest(editor,test);
            } else if(test.contains("import")) {
                if(editor.pages->count()!=0 || editor.objects->count()!=0 || editor.undoAction->isEnabled()) throw std::runtime_error("empty startup created document state");
                for(auto *action:editor.projectActions) if(action->isEnabled()) throw std::runtime_error("empty startup enabled project action");
                if(editor.send({{"action","undo"}})) throw std::runtime_error("empty startup accepted undo");
                --editor.failures;
                if(!editor.send(test.value("import").toObject()) || editor.pages->count()!=1 || editor.objects->count()!=0) throw std::runtime_error("startup import failed");
                editor.addTextAction->trigger();
                if(editor.objects->count()!=1 || editor.selectedId.isEmpty()) throw std::runtime_error("manual creation failed");
                const auto identity=editor.selectedId;
                const auto accepted=editor.selected;
                QGraphicsTextItem sourceConstructor(QStringLiteral(""));
                (void)sourceConstructor.document();
                const auto sourceOrigin=sourceConstructor.boundingRect().center();
                if(accepted.value("font_family").toString().isEmpty() || accepted.value("transform_origin").toArray()!=QJsonArray{sourceOrigin.x(),sourceOrigin.y()}) throw std::runtime_error(QString("new text constructor defaults differ: family=%1 actual=%2,%3 expected=%4,%5").arg(accepted.value("font_family").toString()).arg(accepted.value("transform_origin").toArray()[0].toDouble()).arg(accepted.value("transform_origin").toArray()[1].toDouble()).arg(sourceOrigin.x()).arg(sourceOrigin.y()).toStdString());
                const auto p=accepted.value("position").toArray();
                const int right=p[0].toInt()+accepted.value("width").toInt(), bottom=p[1].toInt()+80;
                if(editor.send({{"action","add_text"},{"item",accepted},{"bounds",QJsonArray{p[0],p[1],right,bottom}}})) throw std::runtime_error("duplicate manual identity accepted");
                --editor.failures;
                if(editor.send({{"action","add_text"},{"item",accepted},{"bounds",QJsonArray{-1,p[1],right,bottom}}})) throw std::runtime_error("negative manual bounds accepted");
                --editor.failures;
                if(editor.selected!=accepted || editor.objects->count()!=1) throw std::runtime_error("rejected manual creation changed state");
                editor.undoAction->trigger();
                if(editor.objects->count()!=0) throw std::runtime_error("manual creation undo failed");
                editor.redoAction->trigger();
                if(editor.selectedId!=identity) throw std::runtime_error("manual redo changed identity");
                QInputMethodEvent ime; ime.setCommitString(QString::fromUtf8("ทดสอบข้อความ")); QApplication::sendEvent(editor.text,&ime);
                editor.text->insertPlainText(QString::fromUtf8(" <tag>&\n😀")); editor.apply->click();
                const auto edited=editor.selected;
                editor.undoAction->trigger(); editor.redoAction->trigger();
                if(editor.selected!=edited) throw std::runtime_error("manual content redo changed state");
                editor.removeTextAction->trigger();
                if(editor.objects->count()!=0) throw std::runtime_error("manual deletion failed");
                editor.undoAction->trigger();
                if(editor.selected!=edited) throw std::runtime_error("manual deletion undo changed state");
                editor.redoAction->trigger(); editor.undoAction->trigger();
                if(editor.selectedId!=identity) throw std::runtime_error("manual deletion redo lost identity");
            } else {
            if(editor.objects->count()==0) throw std::runtime_error("selftest requires text objects");
            editor.objects->setCurrentRow(0);
            const auto original=editor.selected;
            const int objectCount=editor.objects->count();
            editor.removeTextAction->trigger();
            if(editor.objects->count()!=objectCount-1) throw std::runtime_error("legacy deletion failed");
            editor.undoAction->trigger();
            if(editor.objects->count()!=objectCount || !editor.object(original.value("object_id").toString())) throw std::runtime_error("legacy deletion undo lost object");
            editor.objects->setCurrentItem(editor.object(original.value("object_id").toString()));
            if(editor.selected!=original) throw std::runtime_error("legacy deletion undo changed restored object");
            if(editor.send({{"action","edit"},{"id",editor.selectedId},{"fields",QJsonObject{{"rotation",999}}}})) throw std::runtime_error("invalid edit unexpectedly accepted");
            --editor.failures;
            if(editor.selected!=original) throw std::runtime_error("rejected edit changed selected document");
            editor.x->setValue(editor.x->value()+7); editor.width->setValue(editor.width->value()+13); editor.rotation->setValue(8); editor.apply->click();
            editor.undoAction->trigger(); editor.redoAction->trigger();
            editor.text->moveCursor(QTextCursor::End); QInputMethodEvent ime; ime.setCommitString(QString::fromUtf8(" ทดสอบ")); QApplication::sendEvent(editor.text,&ime); editor.apply->click();
            editor.undoAction->trigger(); editor.redoAction->trigger();
            if(editor.pages->count()>1) {editor.pages->setCurrentRow(1);editor.pages->setCurrentRow(0);}
            editor.family->setCurrentFont(QFont("Tahoma"));
            if(!editor.selected.value("font_manual").toBool()) throw std::runtime_error("chosen font was not marked manual");
            editor.undoAction->trigger(); editor.redoAction->trigger();
            const auto wholeSize=editor.selected.value("font_size");
            auto selectedRange=editor.text->textCursor(); selectedRange.setPosition(0);
            selectedRange.setPosition(std::min(3,editor.text->document()->characterCount()-1),QTextCursor::KeepAnchor);
            editor.text->setTextCursor(selectedRange); editor.pointSize->setValue(26.5);
            if(editor.selected.value("font_size")!=wholeSize) throw std::runtime_error("selected font size changed whole-item metadata");
            editor.undoAction->trigger(); editor.redoAction->trigger();
            editor.spacing->setValue(1.4);
            editor.alignment->setCurrentIndex(0); editor.alignment->activated(0);
            }
            editor.send({{"action","save"},{"path",test.value("save")}});
            editor.send({{"action","export_image"},{"path",test.value("image")}});
            editor.send({{"action","export_zip"},{"path",test.value("zip")},{"pages",QJsonArray{chapterSelectedOrdinal}}});
            QImage snapshot(editor.size(),QImage::Format_ARGB32); snapshot.fill(Qt::white); editor.render(&snapshot);
            if(!snapshot.save(test.value("snapshot").toString())) ++editor.failures;
            activeEditor=nullptr; return editor.failures?1:0;
        }
        const int status=app->exec(); activeEditor=nullptr; return status;
    } catch(const std::exception &error) { std::fprintf(stderr,"Native editor: %s\n",error.what()); activeEditor=nullptr; return 1; }
    catch(...) { activeEditor=nullptr; return 1; }
}
