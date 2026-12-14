using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Intake.Domain;

/// <summary>Validated, indexed view of the capacity configuration. Bad configuration fails at startup.</summary>
public sealed class CapacityCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly Dictionary<string, Store> _stores;
    private readonly Dictionary<string, CarrierConfig> _carriers;

    public CapacityCatalog(CapacityConfig config)
    {
        _carriers = config.Carriers.ToDictionary(c => c.CarrierCode, StringComparer.Ordinal);
        _stores = config.Stores.ToDictionary(
            s => s.StoreId,
            s => new Store(s, TimeZoneInfo.FindSystemTimeZoneById(s.TimeZone)),
            StringComparer.Ordinal);

        foreach (var store in config.Stores)
        {
            var unknown = store.Carriers.Where(c => !_carriers.ContainsKey(c)).ToList();
            if (unknown.Count > 0)
            {
                throw new InvalidOperationException(
                    $"Store {store.StoreId} is assigned unknown carrier(s): {string.Join(", ", unknown)}.");
            }
        }
    }

    public static CapacityCatalog Parse(string json) =>
        new(JsonSerializer.Deserialize<CapacityConfig>(json, JsonOptions)
            ?? throw new InvalidOperationException("Capacity configuration is empty."));

    public bool TryGetStore(string storeId, [NotNullWhen(true)] out Store? store) =>
        _stores.TryGetValue(storeId, out store);

    public bool TryGetCarrier(string carrierCode, [NotNullWhen(true)] out CarrierConfig? carrier) =>
        _carriers.TryGetValue(carrierCode, out carrier);
}

public sealed record Store(StoreConfig Config, TimeZoneInfo TimeZone);
