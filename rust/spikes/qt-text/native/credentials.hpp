#pragma once

#include <QString>

namespace moxzk::credentials {
QString read(const QString& service);
void write(const QString& service, const QString& secret);
void erase(const QString& service);
void selfTest();
}
