/// <summary>
/// Describes a device or connection update to display in the user interface.
/// </summary>
/// <param name="Key">Stable identifier of the row to update.</param>
/// <param name="Device">Name of the device or application to display.</param>
/// <param name="State">Status text to display for this row.</param>
/// <param name="Remove">Indicates that the row identified by <paramref name="Key"/> should be removed.</param>
/// <param name="RemoveKeyPrefix">Removes rows whose keys start with this prefix.</param>
/// <param name="HardwareOn">Physical device power indicator state; null leaves the indicator unchanged.</param>
/// <param name="ApplicationConnected">Application connection indicator state; null leaves the indicator unchanged.</param>
internal sealed record BridgePeerUpdate(
    string Key,
    string Device,
    string State,
    bool Remove = false,
    string? RemoveKeyPrefix = null,
    bool? HardwareOn = null,
    bool? ApplicationConnected = null);
