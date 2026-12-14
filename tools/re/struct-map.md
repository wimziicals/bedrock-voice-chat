# Struct map (what to find in the client)

Member layouts below are from the current LeviLamina reversed headers (the "answer key" for
shared gameplay classes). Client-only types come from the maintained client SDKs.

## How we source the offsets (decided 2026-11-06 - NO full Ghidra)

Full Ghidra auto-analysis of the 308 MB client was tried and abandoned (ran 5.5h; research
put the odds of it ever finishing cleanly at ~40%, 16G heap marginal for a 250 MB `.text`).
It is the wrong tool. Instead:

- **Shared chain #3-#6 (Actor -> mBuiltInComponents -> mStateVectorComponent -> mPos, and
  the dimension layout): FREE at build time.** Compile the reader against LeviLamina
  `develop` headers at the matching BDS tag and let `offsetof()` emit the offsets; they
  recompute automatically every update (a tiny C++ offsetof-dump TU feeds the numbers to
  the C# reader). Only `Actor::mBuiltInComponents` reliably moves between builds;
  `mStateVectorComponent` (=0) and `mPos` (=0) are first-members and drift-resistant.
- **Client-only #1/#2/#7: port the METHOD from client SDKs, re-validate ~3-5 values per
  build.** Amethyst (targets the Windows client 1.26.x), Latite, Horion, Flarial. We copy
  their ctor-hook + signature-scan pattern, NOT their stale numbers, and re-check each value
  against the target `Minecraft.Windows.exe` with a libhat/lief byte-pattern scan or by
  loading FloppyDolphin57's pre-analyzed IDA DB ("The Flopper Databases", linked from the
  bedrock-native-modding wiki). Our on-disk client is not encrypted, so the DB/accessor
  reads need no decryption step (verified; a research subagent assumed otherwise).

Nothing upstream is pinned to exactly 1.26.62.1 (LeviLamina ~1.26.60, Amethyst ~1.26.42), so
absolute offsets / RVAs / vtable indices must be verified once against our build.

**Maintained server symbol maps (secondary).** EndstoneMC
`src/bedrock/symbols/{windows,linux}.h` - per-version `{mangled_name, offset}` arrays for the
SERVER, via `scripts/dump_symbols.py` (lief + byte-pattern, no PDB needed since ~1.21).
Mangled names transfer to the client (same MSVC mangling); offsets are server RVAs. Our exact
accessors aren't in their curated set, but their dumper is the template for our per-build
client sig-refresh.

## Entity hierarchy

`LocalPlayer : Player : Mob : Actor` (verbatim in LeviLamina `Player.h`/`Mob.h`). A
`LocalPlayer*` IS an `Actor*` at offset 0, so every `Actor` accessor applies to the local
player directly.

## Position (main target) - chain confirmed

`Actor::getPosition()` is INLINE: `return mBuiltInComponents->mStateVectorComponent->mPos;`

- `Actor` holds `ll::TypedStorage<8,24,BuiltInActorComponents> mBuiltInComponents` - an
  **INLINE 24-byte struct, NOT a pointer**. Its address is `actor + offsetof(mBuiltInComponents)`;
  do not dereference to reach it. (LeviLamina `src/mc/world/actor/Actor.h`) **This is the
  offset that moves per build** (BuiltInActorComponents went 4 members/32B at 1.21 -> 3
  members/24B at 1.26.60).
- First member: `ll::TypedStorage<8,8,gsl::not_null<StateVectorComponent*>> mStateVectorComponent`
  at **offset 0** - a **pointer** (dereference it). (LeviLamina
  `src/mc/world/actor/BuiltInActorComponents.h`)
- `struct StateVectorComponent { Vec3 mPos; Vec3 mPosPrev; Vec3 mPosDelta; }` - `mPos` at
  **offset 0**. (LeviLamina `src/mc/deps/vanilla_components/StateVectorComponent.h`; confirmed
  by AmethystAPI too)
- `Vec3` = three contiguous floats x,y,z. (`src/mc/deps/core/math/Vec3.h`)

Read:  `svc = *(StateVectorComponent**)(actor + off_mBuiltInComponents);  pos = *(Vec3*)(svc + 0);`

Fallback via ECS: `Actor::getEntityContext()` + `registry.try_get<StateVectorComponent>()`.

## Dimension - EARLIER PLAN WAS WRONG, corrected

There is **NO 4-byte `DimensionType` int member on `Actor`.** Actor holds
`ll::TypedStorage<8,16,WeakRef<Dimension>> mDimension` (a 16-byte WeakRef). The 4-byte
dimension id lives elsewhere. Three read paths:

- **(b) preferred - EnTT component:** `DimensionTypeComponent.mType` is a 4-byte int at
  offset 0, reached via Actor's `EntityContext` registry `try_get<DimensionTypeComponent>()`.
  Pure read, no per-build function signature. (LeviLamina
  `src/mc/entity/components/DimensionTypeComponent.h`) Same EnTT pattern Latite/Endstone use.
- (a) resolve + call `Actor::getDimensionId() -> DimensionType` (needs an Endstone-style
  signature per build).
- (c) chase `mDimension` WeakRef -> `Dimension*` -> `Dimension::mId`.

Ids: Overworld 0, Nether 1, End 2. Still a 4-byte int once you reach it.

## Local player pointer (client-only)

- **Acquire live `ClientInstance*` (#1):** hook the `ClientInstance` **constructor** and store
  `this` (Amethyst stores it in `GetClientCtx().mClientInstance`; this is literally our use
  case). More robust than a data-pointer signature - zero offset chasing. Re-derive ONE
  signature (ctor or `onStartJoinGame`) per build. We already hook DX Present; sample from
  there once the pointer is cached. (Amethyst
  `Community-Headers/mc/src-client/common/client/game/ClientInstance.hpp`; `src/hooks/client/Client.cpp`)
- **`ClientInstance -> LocalPlayer` (#2):** this is a **VTABLE call**, not a flat data member.
  Latite: `callVirtual<LocalPlayer*>(this, 0x1E)`; Amethyst docs put `getLocalPlayer` near
  vtable index 29 (0x1D). The target is a one-line `mov rax,[rcx+disp]`, so you can also just
  read `disp` and use it as a flat offset. **Re-validate the index/disp per build** (the
  0x1E vs 0x1D disagreement = verify against our binary).

## World-grouping key

- **Preferred (#7): key on `ClientInstance::onStartJoinGame`.** Its signature already carries
  `serverName` / `worldName` / `multiplayerCorrelationId` - a ready-made per-world grouping
  key captured at join, using the SAME ctor-hook infra as #1 (Amethyst already fires
  `OnStartJoinGameEvent` there). Zero extra per-build cost beyond that one signature.
- Raw `NetworkIdentifier` holder is an **OPEN item** - no client project surfaces a clean
  per-server NID (the client has one connection). The TYPE is fully defined (`getHash()->uint64`,
  `mNetherNetId`, `mGuid`, `mType`; LeviLamina `src/mc/network/NetworkIdentifier.h`), but if we
  ever need the raw NID: `ClientInstance -> minecraft -> network system` (Amethyst
  `ClientOrServerNetworkSystemRef.hpp`), RakPeer remote address, or the NetherNet connection
  id. Prefer the join-strings key.

## In-binary anchor strings (for the targeted per-build validation scan)

Use these to confirm/cut signatures against the real 1.26.62.1 binary (findBytes + xref), NOT
a full analysis. EnTT/content strings are referenced by code; mangled fragments confirm you
are on the right function.

Content / EnTT type names (strongest code anchors):

    StateVectorComponent
    ActorRotationComponent
    DimensionTypeComponent
    minecraft:overworld

Mangled signature fragments that name our targets (seen in .rdata/.data):

    VLocalPlayer@@            VClientInstance@@          VNetworkIdentifier@@
    VActor@@                  VPlayer@@                  VMob@@   VLevel@@  VDimension@@
    UStateVectorComponent@@   UActorRotationComponent@@
    VClientInstanceScreenModel@@

Named helpers worth cross-referencing:

    PlayerFetchUtils
    LocalPlayerChangedConnector::createLocalPlayerChangedCallback
    MinecraftGame::_createClientInstance
    ClientInstance::_startExternalNetworkWorld
    ClientInstance::onStartJoinGame
    ClientInstance::linkToPage

Note: standalone `.?AVActor@@`-style type descriptors are ABSENT for gameplay classes in this
build, so do not rely on Ghidra RTTI recovery to name them.
