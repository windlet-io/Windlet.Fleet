# Windlet.Fleet

Rents and releases the GPU machines behind Windlet's fleet, from GPU providers, so a machine is held only while an order
needs it (behavioralstate/spec#130). It is a processing component: it consumes commands from `sbq-windlet-fleet`, calls
a provider through the `IProvisioner` seam inside each handler, and appends events under `WindletFleet`. When to rent,
release or reconcile is market-pm's decision (Windlet.ProcessManagers).

- **Providers:** Verda is the first, rented on demand; another provider is one more adapter behind the same seam. No
  adapter is wired yet: a rent is refused with `no-provider`, in the order's words.
- **The design:** spec#130 holds it: its decisions, the seam, and what Sudio's use of Verda taught.
- **The rules every change is held to:** [`.github/instructions/general.instructions.md`](.github/instructions/general.instructions.md),
  with the lifecycle every Windlet repository shares, `Windlet.Api/SDLC.md`.

## Commands

All are `x-scope: platform`, sent by market-pm through the edge. The aggregate is `Renting`, one stream per machine, keyed
by the machine's Windlet id.

| Command | Produces |
|---|---|
| `rent-machine` | `MachineRentingV1` with the provider's id and price, or `MachineRentRefusedV1` with `no-provider`, `no-offer`, `no-disk`, `no-capacity` or `refused`. A provider that did not decide records nothing. An id is rented once: another try is another id. |
| `release-machine` | `MachineReleasedV1` once the machine and all its rent made are gone. What could not go is logged for a person and records nothing, so the command can come again. |
| `reconcile-machines` | Releases what a provider lists under this environment's names and the store does not hold, past the command's `GraceSeconds`, or holds as refused or released, recording nothing: the log names it. A machine held and listed as failed or gone gets `MachineReleasedV1` with `failed-at-provider`. One no provider lists any more stays held until market-pm's `release-machine`. |

## Running it

`dotnet run --project src/Host` against the testbed's store and broker. `appsettings.Development.json` holds their
placeholders. The settings, from the environment in production:

| Setting | |
|---|---|
| `EVENTSTORE_LINK`, `EVENTSTORE_CERTIFICATE`, `EVENTSTORE_CERTIFICATEPRIVATEKEY`, `BUS_LINK` | The store and the broker. |
| `QUEUE_NAME`, `EVENT_CATEGORY`, `CLOUD_REQUEST_SOURCE` | `sbq-windlet-fleet`, `WindletFleet`, `fleet`. |
| `MACHINE_NAME_PREFIX` | What every machine's name starts with, the environment's own (`windlet-m-` in production, `windlet-testbed-m-` in Development). A reconcile touches nothing outside it, so a testbed and production can share a provider's project. |
