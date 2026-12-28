internal sealed record BridgePeerUpdate(
    string Key,
    string Device,
    string State,
    bool Remove = false,
    string? RemoveKeyPrefix = null,
    bool? HardwareOn = null,
    bool? ApplicationConnected = null);
