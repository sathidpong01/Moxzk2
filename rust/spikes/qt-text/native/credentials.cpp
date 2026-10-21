#include "credentials.hpp"

#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <wincred.h>

#include <QByteArray>
#include <QStringConverter>
#include <QUuid>

#include <memory>
#include <stdexcept>

namespace moxzk::credentials {
namespace {
const QString user = QStringLiteral("api_key");

[[noreturn]] void fail() {
    throw std::runtime_error("Windows credential operation failed");
}

struct FreeCredential {
    void operator()(CREDENTIALW* value) const noexcept {
        if (value) {
            if (value->CredentialBlob && value->CredentialBlobSize <= CRED_MAX_CREDENTIAL_BLOB_SIZE)
                SecureZeroMemory(value->CredentialBlob, value->CredentialBlobSize);
            CredFree(value);
        }
    }
};
using Credential = std::unique_ptr<CREDENTIALW, FreeCredential>;

void validateTarget(const QString& target) {
    if (target.isEmpty() || target.size() > CRED_MAX_GENERIC_TARGET_NAME_LENGTH
        || target.contains(QChar(u'\0')))
        fail();
}

Credential load(const QString& target) {
    validateTarget(target);
    PCREDENTIALW value = nullptr;
    if (CredReadW(reinterpret_cast<LPCWSTR>(target.utf16()), CRED_TYPE_GENERIC, 0, &value))
        return Credential(value);
    if (GetLastError() != ERROR_NOT_FOUND)
        fail();
    return {};
}

QString username(const CREDENTIALW& value) {
    if (!value.UserName)
        return {};
    size_t length = 0;
    while (length <= CRED_MAX_USERNAME_LENGTH && value.UserName[length] != L'\0')
        ++length;
    if (length > CRED_MAX_USERNAME_LENGTH)
        fail();
    return QString::fromWCharArray(value.UserName, static_cast<qsizetype>(length));
}

QString decode(const CREDENTIALW& value) {
    if (value.CredentialBlobSize > CRED_MAX_CREDENTIAL_BLOB_SIZE
        || (value.CredentialBlobSize && !value.CredentialBlob))
        fail();
    const QByteArrayView bytes(reinterpret_cast<const char*>(value.CredentialBlob),
                               static_cast<qsizetype>(value.CredentialBlobSize));
    // Python's UTF-16 decoder recognizes a BOM and otherwise uses Windows little endian.
    QStringDecoder utf16(QStringDecoder::Utf16, QStringConverter::Flag::Stateless);
    QString result = utf16(bytes);
    if (!utf16.hasError() && value.CredentialBlobSize % 2 == 0)
        return result;
    QStringDecoder utf8(QStringDecoder::Utf8, QStringConverter::Flag::Stateless);
    result = utf8(bytes);
    if (utf8.hasError())
        fail();
    return result;
}

void putBytes(const QString& target, const QString& name, QByteArrayView bytes) {
    validateTarget(target);
    if (name.isEmpty() || name.size() > CRED_MAX_USERNAME_LENGTH
        || name.contains(QChar(u'\0')) || bytes.size() > CRED_MAX_CREDENTIAL_BLOB_SIZE)
        fail();
    CREDENTIALW value{};
    value.Type = CRED_TYPE_GENERIC;
    value.TargetName = const_cast<LPWSTR>(reinterpret_cast<LPCWSTR>(target.utf16()));
    value.UserName = const_cast<LPWSTR>(reinterpret_cast<LPCWSTR>(name.utf16()));
    value.CredentialBlobSize = static_cast<DWORD>(bytes.size());
    value.CredentialBlob = reinterpret_cast<LPBYTE>(const_cast<char*>(bytes.data()));
    value.Persist = CRED_PERSIST_ENTERPRISE;
    if (!CredWriteW(&value, 0))
        fail();
}

void put(const QString& target, const QString& name, const QString& secret) {
    if (secret.size() > CRED_MAX_CREDENTIAL_BLOB_SIZE / 2)
        fail();
    putBytes(target, name, QByteArrayView(reinterpret_cast<const char*>(secret.utf16()),
                                         secret.size() * 2));
}

void remove(const QString& target) {
    validateTarget(target);
    if (!CredDeleteW(reinterpret_cast<LPCWSTR>(target.utf16()), CRED_TYPE_GENERIC, 0)
        && GetLastError() != ERROR_NOT_FOUND)
        fail();
}

void check(bool condition) {
    if (!condition)
        throw std::runtime_error("Windows credential self-test failed");
}
}

QString read(const QString& service) {
    auto value = load(service);
    if (!value || username(*value) != user)
        value = load(user + u'@' + service);
    return value ? decode(*value) : QString();
}

void write(const QString& service, const QString& secret) {
    validateTarget(service);
    // Validate the new value before moving any existing account's credential.
    if (secret.size() > CRED_MAX_CREDENTIAL_BLOB_SIZE / 2)
        fail();
    auto existing = load(service);
    if (existing) {
        const QString name = username(*existing);
        if (name != user)
            put(name + u'@' + service, name, decode(*existing));
    }
    put(service, user, secret);
}

void erase(const QString& service) {
    for (const QString& target : {service, user + u'@' + service}) {
        auto value = load(target);
        if (value && username(*value) == user)
            remove(target);
    }
}

void selfTest() {
    const QString service = QStringLiteral("Moxzk.NativeTest.")
        + QUuid::createUuid().toString(QUuid::WithoutBraces);
    const QString compound = user + u'@' + service;
    const QString other = QStringLiteral("synthetic_other");
    const QString backup = other + u'@' + service;
    check(!load(service) && !load(compound) && !load(backup));
    const auto cleanup = [&] {
        bool complete = true;
        for (const QString& target : {service, compound, backup}) {
            try { remove(target); } catch (...) { complete = false; }
        }
        if (!complete)
            throw std::runtime_error("Windows credential self-test cleanup failed");
    };
    try {
        const QString secret = QString::fromUtf8("synthetic ไทย \xf0\x9f\x94\x91");
        write(service, secret);
        check(read(service) == secret);
        auto stored = load(service);
        check(stored && stored->Persist == CRED_PERSIST_ENTERPRISE
              && username(*stored) == user);
        put(compound, user, QStringLiteral("fallback"));
        check(read(service) == secret);
        put(service, other, QStringLiteral("other secret"));
        check(read(service) == QStringLiteral("fallback"));
        erase(service);
        check(load(service) && !load(compound));
        check(read(service).isNull());
        putBytes(compound, user, QByteArrayView("\xe0\xb9\x84", 3));
        check(read(service) == QString::fromUtf8("\xe0\xb9\x84"));
        write(service, secret);
        auto saved = load(backup);
        check(saved && username(*saved) == other
              && decode(*saved) == QStringLiteral("other secret"));
        check(read(service) == secret);
        erase(service);
        check(!load(service) && !load(compound) && load(backup));
        put(compound, other, QStringLiteral("compound other"));
        // Match Python's compound fallback even for a mismatched stored username.
        check(read(service) == QStringLiteral("compound other"));
        erase(service);
        check(load(compound) != nullptr);
        remove(compound);
        putBytes(service, user, QByteArrayView("\xff", 1));
        bool rejected = false;
        try { (void)read(service); } catch (const std::runtime_error&) { rejected = true; }
        check(rejected);
        CREDENTIALW malformed{};
        malformed.CredentialBlobSize = CRED_MAX_CREDENTIAL_BLOB_SIZE + 1;
        rejected = false;
        try { (void)decode(malformed); } catch (const std::runtime_error&) { rejected = true; }
        check(rejected);
        malformed.CredentialBlobSize = 1;
        rejected = false;
        try { (void)decode(malformed); } catch (const std::runtime_error&) { rejected = true; }
        check(rejected);
        cleanup();
    } catch (...) {
        try { cleanup(); } catch (...) {
            throw std::runtime_error("Windows credential self-test cleanup failed");
        }
        throw;
    }
}
}
