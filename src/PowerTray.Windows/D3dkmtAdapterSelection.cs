namespace PowerTray.Windows;

internal readonly record struct EnumeratedD3dkmtAdapter(uint Handle, int LuidHighPart, uint LuidLowPart);

/// <summary>
/// Pure handle-lifecycle and discrete-adapter selection helper for D3DKMTEnumAdapters2 (F28).
/// Guarantees every non-zero adapter handle returned by D3DKMTEnumAdapters2 is closed
/// exactly once in a single outer finally block, even on early exact-match return or exception.
/// </summary>
internal static class D3dkmtAdapterSelection
{
    public static (string? LuidTag, double? DedicatedVramMb) DiscoverDiscreteAdapterLuid(
        IReadOnlyList<EnumeratedD3dkmtAdapter> adapters,
        string discreteName,
        Func<uint, (string? AdapterString, ulong DedicatedBytes)> queryAdapterInfo,
        Action<uint> closeAdapter)
    {
        try
        {
            string? vendorFallbackLuid = null;
            double? vendorFallbackVramMb = null;
            string? fallbackLuid = null;
            double? fallbackVramMb = null;

            for (int i = 0; i < adapters.Count; i++)
            {
                EnumeratedD3dkmtAdapter adapter = adapters[i];
                if (adapter.Handle == 0)
                {
                    continue;
                }

                (string? adapterStr, ulong dedBytes) = queryAdapterInfo(adapter.Handle);
                string luidTag = $"luid_0x{adapter.LuidHighPart:x8}_0x{adapter.LuidLowPart:x8}";
                double vramMb = Math.Round(dedBytes / (1024.0 * 1024.0), 0);

                // Prefer exact/specific adapter name match first so multi-dGPU hosts bind each adapter to its own LUID (F09).
                if (!string.IsNullOrWhiteSpace(adapterStr) &&
                    !string.IsNullOrWhiteSpace(discreteName) &&
                    (adapterStr.Contains(discreteName, StringComparison.OrdinalIgnoreCase) ||
                     discreteName.Contains(adapterStr, StringComparison.OrdinalIgnoreCase)))
                {
                    return (luidTag, vramMb > 0 ? vramMb : null);
                }

                if (!string.IsNullOrWhiteSpace(adapterStr) &&
                    vendorFallbackLuid is null &&
                    (adapterStr.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ||
                     adapterStr.Contains("RTX", StringComparison.OrdinalIgnoreCase) ||
                     adapterStr.Contains("GeForce", StringComparison.OrdinalIgnoreCase) ||
                     adapterStr.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase)))
                {
                    vendorFallbackLuid = luidTag;
                    vendorFallbackVramMb = vramMb > 0 ? vramMb : null;
                }

                // Secondary fallback: dedicated VRAM >= 1024 MB identifies discrete GPU.
                if (vramMb >= 1024.0 && fallbackLuid is null)
                {
                    fallbackLuid = luidTag;
                    fallbackVramMb = vramMb;
                }
            }

            if (vendorFallbackLuid is not null)
            {
                return (vendorFallbackLuid, vendorFallbackVramMb);
            }

            return (fallbackLuid, fallbackVramMb);
        }
        finally
        {
            for (int i = 0; i < adapters.Count; i++)
            {
                uint h = adapters[i].Handle;
                if (h == 0)
                {
                    continue;
                }

                try
                {
                    closeAdapter(h);
                }
                catch
                {
                    // Continue closing remaining adapter handles even if one close fails.
                }
            }
        }
    }
}
