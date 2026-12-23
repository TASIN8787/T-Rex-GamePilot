using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Hardware;

namespace TRex.GamePilot.Hardware;

/// <summary>
/// Validates raw numeric sensor values and assigns canonical units and quality states.
/// Never substitutes 0 for missing data and never clamps impossible values to look valid.
/// </summary>
public static class SensorReadingNormalizer
{
    public static string GetCanonicalUnit(HardwareSensorType sensorType) => sensorType switch
    {
        HardwareSensorType.Temperature => "°C",
        HardwareSensorType.Load => "%",
        HardwareSensorType.Clock => "MHz",
        HardwareSensorType.Voltage => "V",
        HardwareSensorType.Power => "W",
        HardwareSensorType.Fan => "RPM",
        HardwareSensorType.Flow => "L/h",
        HardwareSensorType.Control => "%",
        HardwareSensorType.Level => "%",
        HardwareSensorType.Data => "GB",
        HardwareSensorType.SmallData => "MB",
        HardwareSensorType.Throughput => "MB/s",
        HardwareSensorType.Frequency => "Hz",
        _ => string.Empty,
    };

    public static HardwareSensorReading Normalize(
        string sensorId,
        string deviceId,
        string deviceName,
        HardwareCategory category,
        string sensorName,
        HardwareSensorType sensorType,
        double? rawValue,
        DateTimeOffset timestampUtc,
        string providerName,
        string? rawUnitOverride = null)
    {
        var unit = string.IsNullOrWhiteSpace(rawUnitOverride)
            ? GetCanonicalUnit(sensorType)
            : rawUnitOverride;

        if (!rawValue.HasValue)
        {
            return new HardwareSensorReading(
                sensorId,
                deviceId,
                deviceName,
                category,
                sensorName,
                sensorType,
                null,
                unit,
                timestampUtc,
                providerName,
                SensorQuality.Unavailable,
                "Sensor returned no value.");
        }

        var value = rawValue.Value;
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return new HardwareSensorReading(
                sensorId,
                deviceId,
                deviceName,
                category,
                sensorName,
                sensorType,
                null,
                unit,
                timestampUtc,
                providerName,
                SensorQuality.InvalidReading,
                "Sensor reported NaN or Infinity.");
        }

        var invalidReason = ValidatePhysicalRange(sensorType, value);
        if (invalidReason is not null)
        {
            return new HardwareSensorReading(
                sensorId,
                deviceId,
                deviceName,
                category,
                sensorName,
                sensorType,
                null,
                unit,
                timestampUtc,
                providerName,
                SensorQuality.InvalidReading,
                invalidReason);
        }

        return new HardwareSensorReading(
            sensorId,
            deviceId,
            deviceName,
            category,
            sensorName,
            sensorType,
            value,
            unit,
            timestampUtc,
            providerName,
            SensorQuality.Valid);
    }

    private static string? ValidatePhysicalRange(HardwareSensorType sensorType, double value) => sensorType switch
    {
        HardwareSensorType.Temperature when value is < -50.0 or > 200.0 =>
            $"Temperature reading {value:0.#}°C is outside plausible physical bounds (-50°C to 200°C).",
        HardwareSensorType.Load or HardwareSensorType.Control or HardwareSensorType.Level when value is < 0.0 or > 100.5 =>
            $"Percentage reading {value:0.#}% is outside valid bounds (0% to 100%).",
        HardwareSensorType.Fan when value is < 0.0 or > 25_000.0 =>
            $"Fan speed {value:0.#} RPM is outside plausible bounds (0 to 25000 RPM).",
        HardwareSensorType.Clock when value is < 0.0 or > 20_000.0 =>
            $"Clock frequency {value:0.#} MHz is outside plausible bounds.",
        HardwareSensorType.Power when value is < 0.0 or > 5_000.0 =>
            $"Power reading {value:0.#} W is outside plausible bounds.",
        HardwareSensorType.Voltage when value is < -5.0 or > 50.0 =>
            $"Voltage reading {value:0.##} V is outside plausible bounds.",
        HardwareSensorType.Data or HardwareSensorType.SmallData or HardwareSensorType.Throughput or HardwareSensorType.Flow or HardwareSensorType.Frequency when value < 0.0 =>
            $"Negative reading {value:0.##} is invalid for {sensorType}.",
        _ => null,
    };
}
