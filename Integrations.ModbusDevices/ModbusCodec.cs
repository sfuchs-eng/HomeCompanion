using System.Buffers.Binary;
using HomeCompanion.Values;
using UnitsNet;

namespace HomeCompanion.Integrations.ModbusDevices;

/// <summary>Converts raw Modbus register data to and from generic physical values.</summary>
public static class ModbusCodec
{
    /// <summary>Decodes a register payload according to endpoint configuration.</summary>
    public static object Decode(byte[] data, ModbusBusMappingConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(configuration);

        double raw = configuration.ElementType switch
        {
            ModbusElementType.Boolean => throw new InvalidOperationException("Boolean values are decoded from coil APIs, not register payloads."),
            ModbusElementType.Int16 => ReadInt16(data),
            ModbusElementType.UInt16 => ReadUInt16(data),
            ModbusElementType.Int32 => ReadInt32(data, configuration.WordOrder),
            ModbusElementType.UInt32 => ReadUInt32(data, configuration.WordOrder),
            ModbusElementType.Float32 => ReadFloat32(data, configuration.WordOrder),
            ModbusElementType.Float64 => throw new NotSupportedException("Float64 requires eight register bytes and is not implemented by this initial codec."),
            _ => throw new NotSupportedException($"Unsupported Modbus element type '{configuration.ElementType}'.")
        };

        return raw * configuration.Factor + configuration.Offset;
    }

    /// <summary>Decodes a register payload and converts it to a configured UnitsNet quantity when applicable.</summary>
    public static object Decode(
        byte[] data,
        ModbusBusMappingConfiguration configuration,
        Type targetType,
        ValueUnitInfo? unitInfo)
    {
        ArgumentNullException.ThrowIfNull(targetType);

        var decoded = Decode(data, configuration);
        if (targetType.IsEnum)
            return DecodeEnum(Convert.ToDouble(decoded, System.Globalization.CultureInfo.InvariantCulture), targetType);

        if (unitInfo is null || !typeof(IQuantity).IsAssignableFrom(targetType))
            return decoded;

        var physical = Convert.ToDouble(decoded, System.Globalization.CultureInfo.InvariantCulture);
        return Quantity.TryFrom(physical, unitInfo.QuantityName, unitInfo.UnitName, out var quantity)
            ? quantity
            : decoded;
    }

    /// <summary>Encodes a physical value to raw register bytes.</summary>
    public static byte[] Encode(object value, ModbusBusMappingConfiguration configuration)
        => Encode(value, configuration, null);

    /// <summary>Encodes a physical value to raw register bytes, including UnitsNet quantity conversion.</summary>
    public static byte[] Encode(object value, ModbusBusMappingConfiguration configuration, ValueUnitInfo? unitInfo)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(configuration);

        var physical = GetPhysicalValue(value, unitInfo);
        if (configuration.Minimum is double minimum && physical < minimum)
            throw new ArgumentOutOfRangeException(nameof(value), $"Value below Modbus endpoint minimum {minimum}.");
        if (configuration.Maximum is double maximum && physical > maximum)
            throw new ArgumentOutOfRangeException(nameof(value), $"Value above Modbus endpoint maximum {maximum}.");

        var raw = (physical - configuration.Offset) / configuration.Factor;
        if (!double.IsFinite(raw))
            throw new ArgumentOutOfRangeException(nameof(value), "The encoded value is not finite.");

        return configuration.ElementType switch
        {
            ModbusElementType.Int16 => Encode16(unchecked((short)Math.Round(raw, MidpointRounding.AwayFromZero))),
            ModbusElementType.UInt16 => Encode16(unchecked((ushort)Math.Round(raw, MidpointRounding.AwayFromZero))),
            ModbusElementType.Int32 => Encode32(unchecked((uint)Math.Round(raw, MidpointRounding.AwayFromZero)), configuration.WordOrder),
            ModbusElementType.UInt32 => Encode32(unchecked((uint)Math.Round(raw, MidpointRounding.AwayFromZero)), configuration.WordOrder),
            ModbusElementType.Float32 => EncodeFloat32((float)raw, configuration.WordOrder),
            ModbusElementType.Float64 => throw new NotSupportedException("Float64 encoding is not implemented by this initial codec."),
            _ => throw new NotSupportedException($"Unsupported Modbus element type '{configuration.ElementType}'.")
        };
    }

    /// <summary>Gets the numeric physical value represented by a scalar or UnitsNet quantity.</summary>
    public static double GetPhysicalValue(object value, ValueUnitInfo? unitInfo)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (value is IQuantity quantity)
        {
            if (unitInfo is not null
                && Quantity.TryFrom(1d, unitInfo.QuantityName, unitInfo.UnitName, out var configuredUnitQuantity)
                && configuredUnitQuantity is not null)
            {
                try
                {
                    return quantity.ToUnit(configuredUnitQuantity.Unit).As(configuredUnitQuantity.Unit);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        $"Cannot convert UnitsNet quantity '{quantity.QuantityInfo.Name}' to configured unit '{unitInfo.QuantityName}:{unitInfo.UnitName}'.",
                        ex);
                }
            }

            throw new InvalidOperationException($"UnitsNet quantity '{quantity.QuantityInfo.Name}' has no usable Modbus unit metadata.");
        }

        if (value.GetType().IsEnum)
        {
            ValidateEnumValue(value);
            return GetEnumNumericValue(value);
        }

        return Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static double ReadInt16(byte[] data)
    {
        EnsureLength(data, 2);
        return BinaryPrimitives.ReadInt16BigEndian(data);
    }

    private static double ReadUInt16(byte[] data)
    {
        EnsureLength(data, 2);
        return BinaryPrimitives.ReadUInt16BigEndian(data);
    }

    private static double ReadInt32(byte[] data, ModbusWordOrder wordOrder)
    {
        EnsureLength(data, 4);
        return unchecked((int)ReadUInt32(data, wordOrder));
    }

    private static double ReadUInt32(byte[] data, ModbusWordOrder wordOrder)
    {
        EnsureLength(data, 4);
        Span<byte> first = stackalloc byte[2];
        Span<byte> second = stackalloc byte[2];

        if (wordOrder == ModbusWordOrder.LowHigh)
        {
            data.AsSpan(2, 2).CopyTo(first);
            data.AsSpan(0, 2).CopyTo(second);
        }
        else
        {
            data.AsSpan(0, 2).CopyTo(first);
            data.AsSpan(2, 2).CopyTo(second);
        }

        if (wordOrder == ModbusWordOrder.ByteSwap)
        {
            return ((uint)SwapBytes(BinaryPrimitives.ReadUInt16BigEndian(first))) << 16
                | SwapBytes(BinaryPrimitives.ReadUInt16BigEndian(second));
        }

        return ((uint)BinaryPrimitives.ReadUInt16BigEndian(first)) << 16
            | BinaryPrimitives.ReadUInt16BigEndian(second);
    }

    private static double ReadFloat32(byte[] data, ModbusWordOrder wordOrder)
    {
        EnsureLength(data, 4);
        var bytes = new byte[4];
        if (wordOrder == ModbusWordOrder.LowHigh)
        {
            data.AsSpan(2, 2).CopyTo(bytes.AsSpan(0, 2));
            data.AsSpan(0, 2).CopyTo(bytes.AsSpan(2, 2));
        }
        else if (wordOrder == ModbusWordOrder.ByteSwap)
        {
            bytes[0] = data[1]; bytes[1] = data[0]; bytes[2] = data[3]; bytes[3] = data[2];
        }
        else
        {
            data.CopyTo(bytes, 0);
        }
        return BitConverter.ToSingle(bytes, 0);
    }

    private static void EnsureLength(byte[] data, int required)
    {
        if (data.Length < required)
            throw new InvalidDataException($"Expected at least {required} bytes, got {data.Length}.");
    }

    private static byte[] Encode16(short value)
    {
        var bytes = new byte[2];
        BinaryPrimitives.WriteInt16BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Encode16(ushort value)
    {
        var bytes = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Encode32(uint value, ModbusWordOrder wordOrder)
    {
        var high = (ushort)(value >> 16);
        var low = (ushort)(value & 0xffff);
        var bytes = new byte[4];

        if (wordOrder == ModbusWordOrder.LowHigh)
        {
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0, 2), low);
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2, 2), high);
        }
        else
        {
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0, 2), high);
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2, 2), low);
        }

        if (wordOrder == ModbusWordOrder.ByteSwap)
        {
            (bytes[0], bytes[1]) = (bytes[1], bytes[0]);
            (bytes[2], bytes[3]) = (bytes[3], bytes[2]);
        }
        return bytes;
    }

    private static byte[] EncodeFloat32(float value, ModbusWordOrder wordOrder)
    {
        var bytes = BitConverter.GetBytes(value);
        if (BitConverter.IsLittleEndian)
            Array.Reverse(bytes);

        if (wordOrder == ModbusWordOrder.LowHigh)
            (bytes[0], bytes[1], bytes[2], bytes[3]) = (bytes[2], bytes[3], bytes[0], bytes[1]);
        else if (wordOrder == ModbusWordOrder.ByteSwap)
            (bytes[0], bytes[1], bytes[2], bytes[3]) = (bytes[1], bytes[0], bytes[3], bytes[2]);
        return bytes;
    }

    private static ushort SwapBytes(ushort value) => (ushort)((value >> 8) | (value << 8));

    private static object DecodeEnum(double numericValue, Type enumType)
    {
        if (!double.IsFinite(numericValue))
            throw new InvalidDataException("Cannot decode a non-finite value to an enum.");

        var integralValue = Math.Round(numericValue, MidpointRounding.AwayFromZero);
        if (integralValue != numericValue)
            throw new InvalidDataException($"Cannot decode non-integral value '{numericValue}' to enum '{enumType.Name}'.");

        var underlyingType = Enum.GetUnderlyingType(enumType);
        object underlyingValue;
        try
        {
            underlyingValue = Convert.ChangeType(integralValue, underlyingType, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception ex)
        {
            throw new InvalidDataException($"Cannot convert value '{numericValue}' to the underlying type of enum '{enumType.Name}'.", ex);
        }

        var enumValue = Enum.ToObject(enumType, underlyingValue);
        if (!IsEnumValueDefined(enumType, enumValue))
            throw new InvalidDataException($"Decoded value '{numericValue}' is not a defined value of enum '{enumType.Name}'.");

        return enumValue;
    }

    private static void ValidateEnumValue(object enumValue)
    {
        if (!IsEnumValueDefined(enumValue.GetType(), enumValue))
            throw new ArgumentOutOfRangeException(nameof(enumValue), $"Enum value '{enumValue}' is not defined by enum '{enumValue.GetType().Name}'.");
    }

    private static bool IsEnumValueDefined(Type enumType, object enumValue)
    {
        if (Enum.IsDefined(enumType, enumValue))
            return true;

        if (enumType.IsDefined(typeof(FlagsAttribute), inherit: false))
        {
            var allowedBits = 0UL;
            foreach (var definedValue in Enum.GetValues(enumType))
                allowedBits |= GetEnumUnsignedValue(definedValue);

            var valueBits = GetEnumUnsignedValue(enumValue);
            return (valueBits & ~allowedBits) == 0;
        }

        return false;
    }

    private static double GetEnumNumericValue(object enumValue)
        => Convert.ToDouble(enumValue, System.Globalization.CultureInfo.InvariantCulture);

    private static ulong GetEnumUnsignedValue(object enumValue)
    {
        var underlyingType = Enum.GetUnderlyingType(enumValue.GetType());
        return Type.GetTypeCode(underlyingType) switch
        {
            TypeCode.SByte => unchecked((ulong)Convert.ToInt64(enumValue, System.Globalization.CultureInfo.InvariantCulture)),
            TypeCode.Int16 => unchecked((ulong)Convert.ToInt64(enumValue, System.Globalization.CultureInfo.InvariantCulture)),
            TypeCode.Int32 => unchecked((ulong)Convert.ToInt64(enumValue, System.Globalization.CultureInfo.InvariantCulture)),
            TypeCode.Int64 => unchecked((ulong)Convert.ToInt64(enumValue, System.Globalization.CultureInfo.InvariantCulture)),
            TypeCode.Byte or TypeCode.UInt16 or TypeCode.UInt32 or TypeCode.UInt64 => Convert.ToUInt64(enumValue, System.Globalization.CultureInfo.InvariantCulture),
            _ => throw new NotSupportedException($"Enum '{enumValue.GetType().Name}' uses unsupported underlying type '{underlyingType.Name}'.")
        };
    }
}
