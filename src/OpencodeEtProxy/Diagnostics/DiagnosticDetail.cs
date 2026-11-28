namespace OpencodeEtProxy.Diagnostics;

internal sealed record DiagnosticDetail(DiagnosticCode Code, long? Line, long? Column);
