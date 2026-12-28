# Modbus device integration specification

## Status and scope

This specification defines the generic Modbus integration extension for HomeCompanion. It supports Modbus TCP and RTU, multiple named routes, direct devices, and Modbus TCP gateways that expose a downstream Modbus RTU bus.

The CTC EcoHeat 400 is only the first concrete use case. CTC register numbers, firmware-specific semantics, scaling, model applicability, and control policies must remain in a separate CTC project and CTC documentation. The public integration must not depend on CTC types or register data.

## Goals

- Support direct Modbus TCP devices.
- Support direct Modbus RTU serial routes.
- Support a single TCP-connected gateway that interfaces multiple RTU slaves on a downstream serial bus.
- Keep the transport, route, device, endpoint, codec, polling, queue, and value-mapping concerns independent.
- Connect a concrete device endpoint directly to an `IValue` through `IValueBusEndpointMapping`.
- Support holding and input registers, coils, and discrete inputs, with the corresponding read/write function groups.
- Provide bounded queuing, serialized route access, retries, stale-data handling, diagnostics, and fail-safe behavior.
- Follow existing HomeCompanion connectivity-provider, event, lifecycle, configuration, and public/private architecture patterns.

## Non-goals

- This project does not implement CTC heat-pump control logic.
- This project does not own CTC register models or CTC safety policies.
- This project does not publish or persist raw Modbus traffic as the primary value model.
- The initial implementation does not require every Modbus function code or every vendor-specific protocol extension.
- Live CTC writes are not part of public integration unit tests.

## Core architecture

### Route

A route represents one independently managed physical connection:

- Direct TCP: one TCP connection to one or more TCP servers or gateways.
- Direct RTU: one serial connection to an RTU bus.
- TCP gateway to RTU: one TCP connection to a gateway, with multiple downstream RTU slaves selected by unit/slave ID.

Each route has exactly one provider and one serialized request executor. Multiple device unit IDs may be mapped on the same route, but their requests must remain serialized on the physical connection.

The route bus ID is a stable string:

```text
modbus://<route-name>
```

The route name identifies the physical route. It does not identify a register or downstream RTU slave.

### Device

A device describes one unit/slave identity on a route:

- Unit/slave ID.
- Human-readable name.
- Enable state.
- Optional device timeout.
- Optional polling interval.
- Optional read-only state.

For direct TCP, the unit ID may be the server's configured unit ID. For direct RTU and TCP-gateway-to-RTU, the unit ID is the downstream RTU slave address.

### Endpoint

`ModbusEndpointAddress` is the exact protocol endpoint for an `IValue` mapping:

- Unit/slave ID.
- Data area: coil, discrete input, input register, or holding register.
- PDU/reference address.
- Address offset convention.
- Register or coil span.
- Read/write access mode.
- Scaling, offset, and encoding metadata.

The endpoint identity is therefore sufficient to resolve an exact mapping without using `IValue.Name` as protocol identity:

```text
(route, unit/slave, data area, reference address, span, offset, access)
```

For a TCP gateway/RTU topology, route identifies the gateway TCP connection and unit/slave ID identifies the downstream RTU device. This is identical to the generic endpoint model used for direct TCP devices.

### `IValue` mapping

`ModbusBusEndpointMapping` extends `ValueBusMapping<string, ModbusEndpointAddress>` and implements `IValueBusEndpointMapping`.

An `IValue` may contain this mapping as an entry in `IValue.BusMappings`:

- Dictionary key: `modbus://<route-name>`.
- Address: `ModbusEndpointAddress`.
- Configuration: `ModbusBusMappingConfiguration`.
- Communication: existing `BusCommunication` receive/transmit flags.

Duplicate endpoint identities on one route are configuration errors. Duplicate mappings for the same address and unit/slave must stop provider startup or raise a diagnostic before polling begins.

## Data areas and function codes

The generic provider separates data areas from function codes:

| Area | Read | Write |
| --- | --- | --- |
| Coil | FC01 | FC05 or FC15 |
| Discrete input | FC02 | Not writable |
| Holding register | FC03 | FC06 or FC16 |
| Input register | FC04 | Not writable |

The first implementation must support FC01/02/03/04 reads and FC15/16 writes where explicitly mapped. FC05/06 may be added without changing the endpoint model.

FC06/15/16 support must never be inferred from a value's presence. The endpoint access mode and provider read-only policy must both permit writes.

## Endpoint codec

`ModbusBusMappingConfiguration` defines generic conversion metadata:

- Element type: boolean, signed/unsigned 16-bit, signed/unsigned 32-bit, float32, or future float64.
- Factor and offset for raw-to-physical conversion.
- Minimum and maximum physical write range.
- High-low or low-high 32-bit register order.
- Optional stale threshold and polling interval.
- Optional display format.

Physical values are converted as:

```text
decoded = raw * factor + offset
encoded = (physical - offset) / factor
```

Codec implementations must reject out-of-range, non-finite, and unsupported encodings. Byte order, word order, signedness, and element width belong to mapping data, not CTC control code.

## Configuration

Configuration is hierarchical and strongly typed:

```text
Modbus:
  Routes:
    <routeName>:
      Enable
      Transport
      Host
      Port
      SerialPort
      BaudRate
      RequestTimeoutMilliseconds
      RetryCount
      RetryDelayMilliseconds
      PollingIntervalMilliseconds
      MaximumRegistersPerRequest
      CommandQueueCapacity
      DefaultUnitId
      ReadOnly
      Devices:
        <unitId>:
          Name
          Enable
          RequestTimeoutMilliseconds
          PollingIntervalMilliseconds
          ReadOnly
```

Route and device configuration rules:

- Route names must be unique and non-empty.
- TCP routes require host and port.
- RTU routes require serial port settings.
- TCP-gateway RTU routes require gateway host/port and downstream unit IDs.
- Unit/slave IDs must be valid for the selected protocol profile.
- Address offset and quantity limits must be explicit and validated.
- The CTC-specific PDU offset is not a generic default.
- Disabled routes remain visible in configuration but publish no data and accept no writes.
- Read-only route/device settings override endpoint write access.

## DI and hosted-service lifecycle

`ModbusExtensionRegistration` registers one keyed `IModbusConnection` and one keyed `ModbusConnectivityProvider` per route.

Each provider implements `IConnectivityProvider` and `IHostedService` and follows existing HomeCompanion lifecycle behavior:

1. Wait for `InitValuesRegistered` before enabling inbound processing.
2. Discover mappings from `IValuesContainer` instances.
3. Filter mappings by exact route bus ID.
4. Reject duplicate endpoint identities.
5. Build route/device indexes without calling `IValue.Initialize(...)`.
6. Start the connection and polling/write worker tasks.
7. Set initialization finished only after startup synchronization and mapping validation complete.
8. Stop workers, cancel in-flight requests, close the route connection, and discard or drain queued writes according to shutdown policy.

Multiple routes operate independently. One route never shares or creates a second physical connection unless explicitly configured as a separate route.

## Connection and transport abstraction

`IModbusConnection` is transport-neutral and testable. FluentModbus is an implementation detail of the TCP/RTU adapters.

Required operations include:

- Connect/disconnect.
- Read coils/discrete inputs.
- Read holding/input registers.
- Write one/multiple coils.
- Write one/multiple holding registers.

Connection state is route-level. TCP gateway reconnects reset one gateway transport; downstream RTU device stale state must be tracked and reported per unit/slave and endpoint.

For TCP-gateway-to-RTU routes, unit/slave IDs must be preserved in every transaction. The gateway transport must never route one device's request using another device's unit ID.

## Polling and batching

Polling is serialized per route. Polling across unit/slave IDs must not overlap or interleave concurrent writes.

Adjacent endpoints may be grouped into one bounded read request only when:

- They use the same route.
- They use the same unit/slave ID.
- They use the same data area.
- Their addresses and spans form an unbroken compatible range.
- The combined quantity does not exceed the route limit.

Batching must retain exact mapping addresses. Decoded values are published once per mapped `IValue`.

Polling interval may be route-wide or endpoint/device-specific. Endpoint-specific configuration takes precedence over device configuration, which takes precedence over route configuration.

## Inbound and outbound events

Inbound register and coil samples publish `ValueUpdateReceived` with:

- Route mapping target `IValue`.
- Physical decoded value.
- UTC timestamp.

If a polling operation is an explicit bus read answer, an integration-specific event derived from `ValueReadAnswerReceived` may also be published. Normal polling must not publish `ValueWriteReceived`.

Outbound writes begin with `ValueWriteRequest`:

1. Resolve the source `IValue` to exactly one route endpoint.
2. Verify receive/transmit communication flags.
3. Verify endpoint access mode and route/device read-only settings.
4. Encode and range-check the physical value.
5. Enqueue a bounded write request.
6. Execute it through the route's serialized worker.
7. Publish an integration-specific acknowledged or failed write event only after the Modbus response.

Queue acceptance is not write success.

## Queue, ordering, and retry behavior

Each route uses a bounded `System.Threading.Channels.Channel<T>` command queue.

- Queue capacity is configurable.
- Queue overflow must reject the write visibly and generate a warning/diagnostic.
- FIFO order is preserved for a route unless an explicitly configured write-priority policy is documented.
- Writes to the same endpoint may coalesce to the latest value.
- Requests for different RTU slaves on a TCP gateway remain serialized on the gateway connection.
- Retry count and delay are route/device configurable.
- Retry must not attempt a write after a read-only or range validation failure.
- Shutdown must not silently drain unacknowledged writes.

## Data quality and stale state

The provider tracks per-endpoint:

- Last successful read timestamp.
- Last read/write failure timestamp.
- Connection state.
- Stale state based on configured stale threshold.
- Repeated timeout and retry exhaustion counters.

A stale value must remain distinguishable from a fresh value. Polling recovery must publish a fresh timestamp before stale state is cleared.

A communication outage must not automatically write neutral or configuration values. Any active-control reset policy belongs to the CTC/specific control project.

## Error handling and diagnostics

The implementation distinguishes:

- Configuration errors.
- DNS and connection failures.
- Request timeout.
- Modbus exception responses.
- Malformed payload length.
- Encoding/range failures.
- Retry exhaustion.
- Queue overflow.
- Stale telemetry.
- Repeated gateway or downstream-slave failures.

The provider logs structured route, unit/slave, data area, address, and endpoint context. Normal polling must not emit per-request debug noise.

Diagnostics should expose route connected state, initialization state, mapped value count, request counts, failures, stale endpoints, and write queue depth.

## Fail-safe behavior

- Default to read-only or no-write when write capability is not unambiguously configured.
- Never infer write access from register size or vendor name.
- Stop route polling/write workers when startup mapping validation fails.
- Reconnect with bounded backoff rather than tight retry loops.
- Mark device data stale after communication gaps.
- Alert on repeated timeout, write failure, stale telemetry, and queue overflow.
- Do not silently retry a persistent configuration write as an active-control loop.
- CTC-specific watchdog refresh, neutral reset, volatile-vs-persistent register separation, and control-loop fallback remain the responsibility of the separate CTC project.

## First use case: CTC EcoHeat 400

The first executable test use case is a named direct Modbus TCP route to the CTC EcoHeat 400:

- Direct TCP transport.
- Unit/slave ID 1 unless live validation proves a route-specific value.
- PDU/reference addresses with offset 0 unless validated otherwise.
- Maximum 100 registers per request.
- Holding-register FC03 reads.
- FC16 writes only after live-write authorization and register validation.

A separate CTC project consumes this integration and owns:

- CTC EcoHeat 400 register JSON or a typed register adapter.
- CTC 16-bit/32-bit scaling and enum semantics.
- CTC volatile 1000-series active-control registers.
- CTC persistent 61500-series configuration registers.
- Display and live-read validation status.
- CTC communication-loss, watchdog, reset, and alert policies.

The generic integration must not contain CTC register constants or CTC model checks.

## TCP gateway to RTU bus scenario

Example:

```text
route: machine-room-gateway
transport: TcpGatewayRtu
host: 192.168.10.20
port: 502
unit/slave 10: downstream inverter
unit/slave 11: downstream meter
unit/slave 12: downstream controller
```

The provider makes one TCP connection to `machine-room-gateway`. Each endpoint uses unit/slave 10, 11, or 12 for the downstream RTU device. Requests are serialized at the gateway route; endpoint maps for each unit must be isolated, stale independently, and never share address keys across unit/slave IDs.

Direct RTU and TCP-gateway-to-RTU routes use the same endpoint and `IValue` mapping model. Only the connection implementation differs.

## Testing

Unit tests must remain offline:

- Endpoint and duplicate endpoint tests.
- Signed/unsigned 16-bit and 32-bit encoding/decoding.
- Factor/offset conversion and range validation.
- High-low, low-high, and byte-swap behavior.
- Coil/discrete input and register data-area tests.
- Queue overflow, coalescing, retry, stale state, and reconnect behavior.
- `TimeProvider`-based deterministic lifecycle tests.
- TCP-gateway RTU tests with fake unit IDs 1 and 2 over one route connection.

Integration tests may use an offline TCP/RTU simulator or fake server. No public test suite may require a live CTC or another field device.

## Acceptance criteria

The implementation is complete when:

- An `IValue` can map directly to an exact Modbus register or coil through `IValueBusEndpointMapping`.
- Direct TCP routes support holding/input registers and coil/discrete input reads.
- Direct TCP routes support validated FC15/FC16 writes.
- Multiple downstream RTU slaves can share one TCP gateway route with unit/slave isolation.
- Duplicate endpoint identities are rejected.
- Polling and writes are serialized per physical route.
- Queue overflow and stale telemetry are visible to diagnostics and logs.
- Read-only, range, timeout, retry, and connection-loss behavior is deterministic.
- CTC-specific implementation remains in a separate project.
