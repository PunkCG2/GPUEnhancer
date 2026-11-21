// texts.h - launcher messages in Spanish, English and Brazilian Portuguese.
#pragma once

#include "result.h"

#include <cstdint>
#include <initializer_list>
#include <string>

struct Texts {
    std::wstring windowTitle;
    std::wstring title;
    std::wstring component;
    std::wstring origin;        // "{0}" = host name
    std::wstring progress;      // "{0}" = file number, "{1}" = file count, "{2}" / "{3}" = MB done / total
    std::wstring verifying;
    std::wstring extracting;
    std::wstring cancel;
    std::wstring cancelling;
    std::wstring retry;
    std::wstring close;
    std::wstring failTitle;
    std::wstring hint;
    std::wstring appMissing;
    std::wstring appStartFailed;  // "{0}" = technical detail
    std::wstring internalError;
    std::wstring reasonNetwork;
    std::wstring reasonSize;
    std::wstring reasonHash;
    std::wstring reasonArchive;
    std::wstring reasonIo;
    std::wstring reasonRefused;
    std::wstring reasonBusy;
    std::wstring reasonCancelled;
    std::wstring reasonOther;
    wchar_t decimalSeparator = L'.';
};

// Texts for the Windows UI language: Spanish, Brazilian Portuguese, otherwise English.
const Texts& CurrentTexts();

// Replaces {0}, {1}, ... in `format` with the arguments in order.
std::wstring Fill(const std::wstring& format, std::initializer_list<std::wstring> args);

// Megabytes with one decimal, using the language's decimal separator.
std::wstring Megabytes(uint64_t bytes, const Texts& texts);

// Localized reason for a failed operation, with its technical detail in English when there is one.
std::wstring ReasonFor(const Texts& texts, const rl::Result& result);
