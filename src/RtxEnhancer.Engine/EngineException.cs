namespace RtxEnhancer.Engine;

/// Error of the engine. The message is shown to the user, so it is written in Spanish.
public sealed class EngineException(string message) : Exception(message);
