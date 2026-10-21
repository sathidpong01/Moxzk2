#pragma once

#include <QtCore/QJsonArray>
#include <QtCore/QJsonObject>
#include <QtWidgets/QGraphicsTextItem>
#include <functional>

namespace MoxzkPage {
QGraphicsTextItem *createTextItem(const QJsonObject &state);
void setOutlines(QGraphicsTextItem *item, const QJsonArray &outlines);
void setCompositionCallback(QGraphicsTextItem *item, std::function<void(bool)> callback);
}
