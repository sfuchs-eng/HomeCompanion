using HomeCompanion.Integrations.ModbusDevices;

namespace HomeCompanion.Tests;

[TestFixture]
public sealed class ModbusCodecTests
{
    [Test]
    public void DecodeUInt16_AppliesFactorAndOffset()
    {
        var config = new ModbusBusMappingConfiguration
        {
            ElementType = ModbusElementType.UInt16,
            Factor = 0.1,
            Offset = 2d
        };

        var decoded = ModbusCodec.Decode([0x01, 0x4A], config);

        Assert.That(decoded, Is.EqualTo(33d));
    }

    [Test]
    public void EncodeInt16_AppliesInverseFactorAndOffset()
    {
        var config = new ModbusBusMappingConfiguration
        {
            ElementType = ModbusElementType.Int16,
            Factor = 0.1,
            Offset = 2d
        };

        var encoded = ModbusCodec.Encode(33d, config);

        Assert.That(encoded, Is.EqualTo(new byte[] { 0x01, 0xEA }));
    }

    [Test]
    public void DecodeInt32_HighLowUsesHighWordFirst()
    {
        var config = new ModbusBusMappingConfiguration
        {
            ElementType = ModbusElementType.Int32,
            WordOrder = ModbusWordOrder.HighLow
        };

        var decoded = ModbusCodec.Decode([0x12, 0x34, 0x56, 0x78], config);

        Assert.That(decoded, Is.EqualTo(0x12345678d));
    }

    [Test]
    public void EncodeRejectsValueOutsideRange()
    {
        var config = new ModbusBusMappingConfiguration
        {
            ElementType = ModbusElementType.UInt16,
            Minimum = 0d,
            Maximum = 100d
        };

        Assert.Throws<ArgumentOutOfRangeException>(() => ModbusCodec.Encode(101d, config));
    }

    [Test]
    public void EndpointAddress_IsValueEqualAcrossIdenticalValues()
    {
        var first = new ModbusEndpointAddress(1, ModbusDataArea.HoldingRegister, 62011, 1, ModbusAccessMode.ReadWrite, 0);
        var second = new ModbusEndpointAddress(1, ModbusDataArea.HoldingRegister, 62011, 1, ModbusAccessMode.ReadWrite, 0);

        Assert.That(first, Is.EqualTo(second));
    }

    [Test]
    public void TcpGatewayEndpoint_UsesUnitIdToSelectDownstreamRtuSlave()
    {
        var slaveOne = new ModbusEndpointAddress(1, ModbusDataArea.HoldingRegister, 100, 1, ModbusAccessMode.Read);
        var slaveTwo = new ModbusEndpointAddress(2, ModbusDataArea.HoldingRegister, 100, 1, ModbusAccessMode.Read);

        Assert.Multiple(() =>
        {
            Assert.That(slaveOne.UnitId, Is.EqualTo((byte)1));
            Assert.That(slaveTwo.UnitId, Is.EqualTo((byte)2));
            Assert.That(slaveOne, Is.Not.EqualTo(slaveTwo));
        });
    }
}
