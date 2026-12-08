// texts.cpp - see texts.h.
#include "texts.h"

#include <windows.h>

#include <cstddef>

namespace {

enum class Language { Spanish, English, PortugueseBrazil };

Language LanguageOf(LANGID id)
{
    if (PRIMARYLANGID(id) == LANG_SPANISH) return Language::Spanish;
    if (PRIMARYLANGID(id) == LANG_PORTUGUESE && SUBLANGID(id) == SUBLANG_PORTUGUESE_BRAZILIAN)
        return Language::PortugueseBrazil;
    return Language::English;
}

Texts BuildSpanish()
{
    Texts t;
    t.windowTitle = L"GPU Enhancer - Componentes";
    t.title = L"Descargando .NET 10 (necesario para GpuEnhancer)";
    t.component = L"Componentes: .NET 10.0.15 Runtime y Desktop Runtime (x64)";
    t.origin = L"Origen: {0}";
    t.progress = L"Archivo {0} de {1}: {2} de {3} MB";
    t.verifying = L"Comprobando la huella SHA-512...";
    t.extracting = L"Descomprimiendo...";
    t.cancel = L"Cancelar";
    t.cancelling = L"Cancelando...";
    t.retry = L"Reintentar";
    t.close = L"Cerrar";
    t.failTitle = L"No se pudo preparar .NET";
    t.hint = L"Si no se puede descargar, instale .NET 10 Desktop Runtime (x64) en este equipo y vuelva a abrir GpuEnhancer.";
    t.appMissing = L"Falta la carpeta app\\GpuEnhancer.exe junto a este programa. Descomprima de nuevo el paquete completo.";
    t.appStartFailed = L"No se pudo abrir la aplicación: {0}";
    t.internalError = L"No se pudo determinar la carpeta del programa o las rutas de .NET.";
    t.reasonNetwork = L"Error de red o del servidor de descarga de Microsoft.";
    t.reasonSize = L"El archivo descargado no tiene el tamaño esperado.";
    t.reasonHash = L"El archivo descargado no coincide con su huella SHA-512. Se ha descartado.";
    t.reasonArchive = L"El archivo descargado no es un paquete válido de .NET 10.";
    t.reasonIo = L"No se pudo escribir en disco o ejecutar el descompresor del sistema.";
    t.reasonRefused = L"Conexión no permitida: la descarga solo usa HTTPS.";
    t.reasonBusy = L"Otra descarga de .NET está en curso y no terminó a tiempo.";
    t.reasonCancelled = L"Cancelado.";
    t.reasonOther = L"No se pudo preparar .NET.";
    t.decimalSeparator = L',';
    return t;
}

Texts BuildEnglish()
{
    Texts t;
    t.windowTitle = L"GPU Enhancer - Components";
    t.title = L"Downloading .NET 10 (needed by GpuEnhancer)";
    t.component = L"Components: .NET 10.0.15 Runtime and Desktop Runtime (x64)";
    t.origin = L"Source: {0}";
    t.progress = L"File {0} of {1}: {2} of {3} MB";
    t.verifying = L"Checking the SHA-512 hash...";
    t.extracting = L"Extracting...";
    t.cancel = L"Cancel";
    t.cancelling = L"Cancelling...";
    t.retry = L"Retry";
    t.close = L"Close";
    t.failTitle = L"Could not prepare .NET";
    t.hint = L"If it cannot be downloaded, install .NET 10 Desktop Runtime (x64) on this computer and open GpuEnhancer again.";
    t.appMissing = L"The folder app\\GpuEnhancer.exe is missing next to this program. Extract the complete package again.";
    t.appStartFailed = L"Could not open the application: {0}";
    t.internalError = L"Could not determine the program folder or the .NET paths.";
    t.reasonNetwork = L"Network error, or an error from the Microsoft download server.";
    t.reasonSize = L"The downloaded file does not have the expected size.";
    t.reasonHash = L"The downloaded file does not match its SHA-512 hash. It was discarded.";
    t.reasonArchive = L"The downloaded file is not a valid .NET 10 package.";
    t.reasonIo = L"Could not write to disk or run the system extractor.";
    t.reasonRefused = L"Connection not allowed: downloads use HTTPS only.";
    t.reasonBusy = L"Another .NET download is running and did not finish in time.";
    t.reasonCancelled = L"Cancelled.";
    t.reasonOther = L"Could not prepare .NET.";
    t.decimalSeparator = L'.';
    return t;
}

Texts BuildPortugueseBrazil()
{
    Texts t;
    t.windowTitle = L"GPU Enhancer - Componentes";
    t.title = L"Baixando o .NET 10 (necessário para o GpuEnhancer)";
    t.component = L"Componentes: .NET 10.0.15 Runtime e Desktop Runtime (x64)";
    t.origin = L"Origem: {0}";
    t.progress = L"Arquivo {0} de {1}: {2} de {3} MB";
    t.verifying = L"Verificando o hash SHA-512...";
    t.extracting = L"Extraindo...";
    t.cancel = L"Cancelar";
    t.cancelling = L"Cancelando...";
    t.retry = L"Tentar novamente";
    t.close = L"Fechar";
    t.failTitle = L"Não foi possível preparar o .NET";
    t.hint = L"Se não for possível baixar, instale o .NET 10 Desktop Runtime (x64) neste computador e abra o GpuEnhancer novamente.";
    t.appMissing = L"A pasta app\\GpuEnhancer.exe não está ao lado deste programa. Extraia o pacote completo novamente.";
    t.appStartFailed = L"Não foi possível abrir o aplicativo: {0}";
    t.internalError = L"Não foi possível determinar a pasta do programa ou os caminhos do .NET.";
    t.reasonNetwork = L"Erro de rede ou do servidor de download da Microsoft.";
    t.reasonSize = L"O arquivo baixado não tem o tamanho esperado.";
    t.reasonHash = L"O arquivo baixado não corresponde ao seu hash SHA-512. Ele foi descartado.";
    t.reasonArchive = L"O arquivo baixado não é um pacote válido do .NET 10.";
    t.reasonIo = L"Não foi possível gravar no disco ou executar o extrator do sistema.";
    t.reasonRefused = L"Conexão não permitida: o download usa somente HTTPS.";
    t.reasonBusy = L"Outro download do .NET está em andamento e não terminou a tempo.";
    t.reasonCancelled = L"Cancelado.";
    t.reasonOther = L"Não foi possível preparar o .NET.";
    t.decimalSeparator = L',';
    return t;
}

}  // namespace

const Texts& CurrentTexts()
{
    static const Texts texts = [] {
        switch (LanguageOf(GetUserDefaultUILanguage())) {
        case Language::Spanish: return BuildSpanish();
        case Language::PortugueseBrazil: return BuildPortugueseBrazil();
        default: return BuildEnglish();
        }
    }();
    return texts;
}

std::wstring Fill(const std::wstring& format, std::initializer_list<std::wstring> args)
{
    std::wstring out = format;
    size_t index = 0;
    for (const std::wstring& arg : args) {
        const std::wstring token = L"{" + std::to_wstring(index) + L"}";
        for (size_t pos = out.find(token); pos != std::wstring::npos; pos = out.find(token, pos + arg.size())) {
            out.replace(pos, token.size(), arg);
        }
        ++index;
    }
    return out;
}

std::wstring Megabytes(uint64_t bytes, const Texts& texts)
{
    const uint64_t tenths = bytes * 10 / (1024ull * 1024ull);
    return std::to_wstring(tenths / 10) + std::wstring(1, texts.decimalSeparator) + std::to_wstring(tenths % 10);
}

std::wstring ReasonFor(const Texts& texts, const rl::Result& result)
{
    std::wstring text;
    switch (result.status) {
    case rl::Status::Ok: return L"";
    case rl::Status::Cancelled: text = texts.reasonCancelled; break;
    case rl::Status::Refused: text = texts.reasonRefused; break;
    case rl::Status::Network: text = texts.reasonNetwork; break;
    case rl::Status::SizeMismatch:
    case rl::Status::TooLarge: text = texts.reasonSize; break;
    case rl::Status::HashMismatch: text = texts.reasonHash; break;
    case rl::Status::BadArchive: text = texts.reasonArchive; break;
    case rl::Status::Io: text = texts.reasonIo; break;
    case rl::Status::Busy: text = texts.reasonBusy; break;
    default: text = texts.reasonOther; break;
    }
    if (!result.detail.empty()) text += L" (" + result.detail + L")";
    return text;
}
