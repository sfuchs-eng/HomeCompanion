# Architecture Specification: HomeCompanion Modularization and Dependency Minimization

Date: 2026-12-27  
Status: Proposed (implementation plan approved for execution)  
Owner: HomeCompanion.Core and HomeCompanion.Server maintainers

## 1. Purpose

Define a target architecture where the public HomeCompanion solution is highly modular and local hosts can select only required feature modules via compile-time project references.

This specification focuses on:

- minimizing hard dependencies in HomeCompanion.Core and HomeCompanion.Server
- making Integrations.*, Logics.*, Logics.*, and Support.* optional modules
- allowing strict no-KNX deployments without KNX compile-time dependencies by selecting Integrations.Knx or not
- preserving existing lifecycle and routing architecture invariants

## 2. Scope

In scope:

- ProjectReference dependency structure inside HomeCompanion solution
- Module composition model for local host applications
- KNX optionality constraints
- Refactoring roadmap and validation matrix

Out of scope:

- Runtime plugin directory loading in this iteration
- Multiple dedicated composition profile files for local host
- Behavioral redesign of ValuesManager or event contracts
- Changes in BHw17Logic or openhab.git repositories

## 3. Locked Architecture Decisions

The following decisions were confirmed and are mandatory for this refactoring:

1. Module loading model: compile-time references in local host only.
2. HomeCompanion.Core must remove direct references to Integrations.*, Logics.*, and KNX transport projects.
3. HomeCompanion.Server keeps ownership of Calendar, MCP, and SystemInfo endpoints in this iteration.
4. No-KNX deployment must have zero KNX compile-time dependencies.
5. Regular dependency composition is used (no separate composition profiles): if KNX is needed, depend on Integrations.Knx; otherwise do not depend on it.
6. This specification file is the steering artifact for the refactor.
7. Support.Knx is allowed to hold KNX configuration/code-generation dependencies for tooling scenarios, so CLI tooling does not need runtime connectivity integrations.

## 4. Current Dependency Baseline

## 4.1 Key Bottlenecks

1. HomeCompanion.Core currently has direct feature and transport references, forcing broad transitive inclusion.
2. HomeCompanion.Local.Server currently composes features through explicit project references, but this is mixed with broad Core coupling.
3. KNX-related dependencies are not isolated enough for strict no-KNX builds.

## 4.2 Current Dependency Diagram

```mermaid
graph TD
    subgraph Foundation
        A[Abstractions]
        B[Base]
        B --> A
    end

    subgraph Transport
        SNK[SRF.Network.Knx]
        SNO[SRF.Network.OpenHab]
        SNM[SRF.Network.Mqtt]
        SNU[SRF.Network.Udp]
        SNX[SRF.Network.Misc]
        SKC[SRF.Knx.Core]
        SKCFG[SRF.Knx.Config]
        SKOH[SRF.Knx.Config.OpenHab]

        SNK --> SNU
        SNK --> SNX
        SNK --> SKC
        SNK --> SKCFG
        SKCFG --> A
        SKCFG --> SKC
        SKOH --> SKCFG
    end

    subgraph Integrations
        IK[Integrations.Knx]
        IOH[Integrations.OpenHab]
        IMQ[Integrations.Mqtt]
        IAL[Integrations.Alerting]
        IIF[Integrations.Influx]
        ISO[Integrations.Sonos]

        IK --> B
        IK --> SNK
        IK --> IOH

        IOH --> B
        IOH --> A
        IOH --> SNO

        IMQ --> B
        IMQ --> IOH
        IMQ --> SNM

        IAL --> B
        IAL --> SNM

        IIF --> A
        ISO --> A
    end

    subgraph Logics
        L[Logics]
        LG[Logics.Garden]
        LM[Logics.MeteoSchweiz]

        L --> B
        L --> IK
        L --> IOH
        L --> LG

        LG --> B
        LG --> IK
        LG --> IOH

        LM --> B
    end

    subgraph Runtime
        C[Core]
        S[Server]
        C --> B
        C --> L
        C --> IK
        C --> IOH
        C --> IMQ
        C --> IAL
        C --> SNK
        C --> SNO
        S --> C
    end

    subgraph SupportAndHost
        SK[Support.Knx]
        SO[Support.OpenHab]
        H[HomeCompanion.Local.Server]

        SK --> IK
        SK --> SKOH
        SO --> IOH
        SO --> SK

        H --> S
        H --> ISO
        H --> LM
    end
```

## 4.3 KNX Cluster in Current State

```mermaid
graph LR
    H[HomeCompanion.Local.Server] --> S[HomeCompanion.Server]
    S --> C[HomeCompanion.Core]
    C --> IK[Integrations.Knx]
    C --> SNK[SRF.Network.Knx]
    IK --> SNK
    IK --> IOH[Integrations.OpenHab]
    SNK --> SKCFG[SRF.Knx.Config]
    SKCFG --> SKC[SRF.Knx.Core]
    SK[Support.Knx] --> IK
    SK --> SKOH[SRF.Knx.Config.OpenHab]
    SKOH --> SKCFG
```

## 5. Target Architecture

## 5.1 Dependency Direction Goals

1. HomeCompanion.Core depends only on foundation and core runtime contracts.
2. HomeCompanion.Server depends on HomeCompanion.Core and server packages only.
3. Integrations.*, Logics.*, and Support.* are optional modules.
4. Local host selects modules via ProjectReference composition profiles.
4. Local host selects modules via regular ProjectReference dependencies.
5. KNX stack appears only when KNX modules are explicitly referenced.

## 5.2 Target Modular Diagram (Generic)

```mermaid
graph TD
    subgraph Foundation
        A[Abstractions]
        B[Base]
        B --> A
    end

    subgraph RuntimeMinimum
        C[Core]
        S[Server]
        C --> B
        S --> C
    end

    subgraph OptionalModules
        I1[Integrations.OpenHab]
        I2[Integrations.Mqtt]
        I3[Integrations.Alerting]
        I4[Integrations.Influx]
        I5[Integrations.Knx]
        I6[Integrations.Sonos]
        L1[Logics]
        L2[Logics.Garden]
        L3[Logics.MeteoSchweiz]
        P1[Support.OpenHab]
        P2[Support.Knx]
    end

    subgraph LocalComposition
        H[HomeCompanion.Local.Server]
        H --> S
        H -. optional .-> I1
        H -. optional .-> I2
        H -. optional .-> I3
        H -. optional .-> I4
        H -. optional .-> I5
        H -. optional .-> I6
        H -. optional .-> L1
        H -. optional .-> L2
        H -. optional .-> L3
        H -. optional .-> P1
        H -. optional .-> P2
    end
```

## 5.3 Target Deployment Variant A: No-KNX

```mermaid
graph LR
    H[HomeCompanion.Local.Server]
    S[HomeCompanion.Server]
    C[HomeCompanion.Core]
    B[HomeCompanion.Base]

    H --> S
    S --> C
    C --> B

    H -. optional .-> IOH[Integrations.OpenHab]
    H -. optional .-> IMQ[Integrations.Mqtt]
    H -. optional .-> IAL[Integrations.Alerting]
    H -. optional .-> IIF[Integrations.Influx]
    H -. optional .-> ISO[Integrations.Sonos]
    H -. optional .-> L[Logics]
    H -. optional .-> LM[Logics.MeteoSchweiz]

    classDef forbidden fill:#ffeeee,stroke:#dd0000,color:#aa0000;
    KNX1[Integrations.Knx]
    KNX2[SRF.Network.Knx]
    KNX3[SRF.Knx.Config]
    class KNX1,KNX2,KNX3 forbidden
```

Constraint: in this variant, no compile-time reference path from H, S, or C to KNX1/KNX2/KNX3 is allowed.
Selection rule: HomeCompanion.Local.Server does not reference Integrations.Knx.

## 5.4 Target Deployment Variant B: KNX Enabled

```mermaid
graph LR
    H[HomeCompanion.Local.Server] --> S[HomeCompanion.Server]
    S --> C[HomeCompanion.Core]
    C --> B[HomeCompanion.Base]

    H --> IK[Integrations.Knx]
    IK --> SNK[SRF.Network.Knx]
    SNK --> SKC[SRF.Knx.Core]
    SNK --> SKCFG[SRF.Knx.Config]

    H --> L[Logics]
    H --> LG[Logics.Garden]
    H --> SO[Support.OpenHab]
    H --> SK[Support.Knx]
```

Selection rule: HomeCompanion.Local.Server references Integrations.Knx (which aggregates KNX low-level dependencies transitively).

## 6. Server and Core Responsibilities in Target State

## 6.1 HomeCompanion.Core

Target role:

- lifecycle orchestration
- extension discovery and registration orchestration
- value routing and model binding infrastructure

Must not directly reference:

- Integrations.*
- Logics.*
- SRF.Network.Knx
- SRF.Knx.*

Module behavior is obtained only if module assemblies are present due to local host references and discovered via existing registration hooks.

## 6.2 HomeCompanion.Server

Target role:

- reusable web host features and common endpoints
- page composition support
- server-level diagnostics and scheduling features

For this iteration, ownership remains in Server for:

- Calendar endpoints
- MCP endpoints
- SystemInfo endpoints

Server must remain free of direct feature module references (KNX, OpenHab, MQTT, Sonos, Logics, Support).

## 7. Existing Hooks to Reuse

Available now:

1. IExtensionRegistration and AddExtensions for module DI registrations.
2. AddConnectivityProviders for auto-registration of providers.
3. AddValuesContainers for auto-registration of value containers.
4. AddLogics for logic discovery with environment filtering.
5. HomeCompanionPageRegistry and IHomeCompanionBlazorPages marker for modular page assembly discovery.

Gap to address in later phase:

- endpoint modularization contract for module-owned HTTP endpoint mapping (not required for this iteration due to locked server endpoint ownership).

Tooling boundary rule:

- Integrations.Knx remains runtime connectivity-focused.
- Support.Knx owns KNX configuration/code-generation dependencies needed by tooling.
- HomeCompanion.Cli should consume Support.Knx for KNX tooling operations and avoid pulling full runtime connectivity integrations where not required.

## 8. Dependency-Cut Matrix

| Area | Current dependency | Target action | Result |
|---|---|---|---|
| Core -> Integrations.Knx | direct ProjectReference | remove | Core is KNX-agnostic |
| Core -> Integrations.OpenHab | direct ProjectReference | remove | Core no longer transitively pulls OpenHab |
| Core -> Integrations.Mqtt | direct ProjectReference | remove | MQTT optional via local composition |
| Core -> Integrations.Alerting | direct ProjectReference | remove | Alerting optional via local composition |
| Core -> Logics | direct ProjectReference | remove | Logic modules optional |
| Logics -> Integrations.Knx/OpenHab | direct ProjectReference | remove | Built-in logic modules are integration-agnostic at compile time |
| Logics.Garden -> Integrations.Knx/OpenHab | direct ProjectReference | remove | Garden logic remains reusable without transport coupling |
| Core -> SRF.Network.Knx/OpenHab | direct ProjectReference | remove | transport stacks optional |
| Local host -> feature modules | mixed hard references | convert to regular explicit references | deterministic modular builds |
| No-KNX variant | transitive leakage risk | enforce forbidden edge checks | strict zero-KNX compile deps |

## 9. Refactoring Roadmap

## Phase 1: Contract and registration hardening

1. Ensure module registrations rely only on extension and discovery contracts.
2. Identify any type usage in Core that requires direct module references; extract contracts into Abstractions/Base if needed.
3. Add compile-time guard comments/tests for forbidden Core references.

Exit criteria:

- Core compiles with only foundation/runtime references.

## Phase 2: Remove Core hard references

1. Remove direct ProjectReference entries from HomeCompanion.Core.csproj to feature/transport modules.
2. Resolve remaining compile errors by moving cross-module contracts to proper layers.
3. Keep behavior unchanged in fully composed local host.

Exit criteria:

- Local host with full module set still starts and functions.

## Phase 3: Normalize regular dependency composition

1. Keep one regular local host project graph and select modules through normal ProjectReference entries.
2. Ensure KNX can be toggled by adding/removing Integrations.Knx reference only (no extra profile files).
3. Keep OpenHAB and other transport dependencies encapsulated inside their Integrations.* projects.

Exit criteria:

- Build passes in no-KNX reference set and in KNX-enabled reference set.

## Phase 4: Support and logic module cleanup

1. Remove accidental dependencies between Support.* and non-required runtime modules where possible.
2. Keep Support.* optional and tooling-oriented.

Exit criteria:

- Support.* can be excluded without affecting runtime host build.

## 10. Verification Matrix

## 10.1 Static dependency checks

1. Recompute ProjectReference graph after each milestone.
2. Validate forbidden edges do not exist:
   - HomeCompanion.Core -> Integrations.*
   - HomeCompanion.Core -> Logics.*
   - HomeCompanion.Core -> SRF.Network.Knx
   - HomeCompanion.Core -> SRF.Knx.*
   - HomeCompanion.Server -> feature module projects

## 10.2 Build matrix

1. Public baseline:

- dotnet build HomeCompanion.slnx

2. Local baseline:

- dotnet build HomeCompanion.Local.slnx

3. Profile A (no-knx):

- local host compiles with no Integrations.Knx reference and no KNX transitive references

4. Profile B (knx-enabled):

- local host compiles when Integrations.Knx is referenced

## 10.3 Runtime smoke checks

1. Startup without KNX modules must complete without type-load or DI failures.
2. Startup with KNX modules must preserve current KNX behavior.
3. Page registry must still discover module pages present in referenced assemblies.

## 11. Risks and Mitigations

1. Hidden transitive type usage from Core into feature modules.
Mitigation: compile-time cutover with strict edge checks and targeted contract extraction.

2. Discovery timing issues if expected assemblies are not loaded.
Mitigation: keep existing assembly loading strategy and validate with profile smoke tests.

3. No-KNX profile accidentally retaining KNX through Support.*
Mitigation: treat Support.Knx as optional and excluded in no-KNX profile.

4. Test coupling to broad runtime composition.
Mitigation: add profile-aware test selection and dependency-isolated unit tests.

## 12. Implementation Notes for Upcoming Work

1. First implementation target is HomeCompanion.Core.csproj dependency pruning.
2. Second target is regular local host module selection through ProjectReference entries in HomeCompanion.Local.Server.csproj.
3. Keep endpoint ownership unchanged in Server during this iteration.
4. If endpoint contribution from modules is needed later, create a dedicated ADR for endpoint module contracts before implementation.

## 13. Acceptance Criteria

This specification is satisfied when:

1. HomeCompanion.Core has no direct feature module references.
2. HomeCompanion.Server remains minimal and feature-agnostic.
3. Local host composes selected modules through regular explicit references (no profile duplication).
4. No-KNX profile has zero KNX compile-time dependencies.
5. KNX-enabled profile remains functional.
6. Logics and Logics.Garden compile without direct Integrations.Knx/OpenHab references.
