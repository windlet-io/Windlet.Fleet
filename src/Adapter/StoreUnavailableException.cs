namespace Adapter;

/// <summary>The store did not answer (unreachable, no leader, past its deadline): no fault of the command being handled.</summary>
public sealed class StoreUnavailableException(string message, Exception inner) : Exception(message, inner);
