# Windlet.Fleet: the rules every change is held to

Windlet.Fleet is the machines Windlet rents from GPU providers to run its fleet's orders, and releases when they have
nothing to run (amarcode-studios/Windlet.Ui#30): a processing component that consumes commands from its queue, calls a
provider inside the handler through the `Provisioner` seam, and appends events. It has no clock: when to rent, release
or reconcile is a command of the market's process manager (market-pm, Windlet.ProcessManagers), and the kinds of
component are `Windlet.Api/ARCHITECTURE.md`. How a change gets from a requirement to production, for the Windlet
repositories together, is the workspace's lifecycle,
[`Windlet.Api/SDLC.md`](https://git.dotquant.io/amarcode-studios/Windlet.Api/src/branch/main/SDLC.md); these are the rules of this
repository's own that it holds every change to, and what its reviewer reads with it.

## Design rules

- **The template:** it is built as every Windlet processing component is, Windlet.Accounting and Windlet.Market alike,
  with what they share copied, never shared as a package:
  - `src/Adapter`: `Worker`, `Mappers`, `Schemas`, `SchemaCatalogue`, `Sender`, `Settings`, `CommandLogScope`, `HostFault`;
  - `src/Domain`: `Aggregates`, `Commands`, `Events`, `Services`, `Ensure`, `Deterministic`;
  - `src/Host`: `Application`, `Program`, `CertManager`, `StoreFaults`, `SharedKurrentDbClient`, `ShippedLogs`, `Dockerfile`,
    the appsettings, and `StoreUnavailableException` in `src/Adapter`;
  - `src/Tests`: `Fakes`, `PayloadSamples`, a harness that sends samples through the Worker and reads the events;
  - around them: `src/Windlet.Fleet.slnx`, `scripts/gate.ps1` and `scripts/gate.sh`, `.github/workflows/ci.yaml`.

  What the template carries holds here as Windlet.Market's instructions state it:
  - who sent a command is lifted off the payload into its events' metadata (`sender-id`, `sender-kind`, Windlet.Ui#48, and an
    agent's key, `sender-key`, `sender-key-label`, Windlet.Ui#184);
  - a message at fault is dead-lettered, while a host fault leaves it queued and stops the host (ARCHITECTURE.md);
  - the logs are shipped as the siblings ship them;
  - a change to the consumer or the store's client is proven on the testbed.

  The `IProvisioner` interface lives in `src/Domain/Services`. It is passed to a command handler as a parameter and never
  stored on the aggregate (ARCHITECTURE.md); its adapters live in `src/Host`, each the only file that names its provider,
  and its fake in `src/Tests/Fakes`.
- A command exists only when it has a schema (`src/Adapter/Schemas/<command>/1.0/schema.json`, with `x-source: fleet`
  and `x-scope: platform`), a mapper, a handler in the Worker, a payload sample and a test. The edge validates and gates
  its own catalogue before the command is queued; the Worker validates against this catalogue before it maps.
- **The provider seam.** Every provider is reached through one interface Windlet owns, `Provisioner`, in Windlet's words:
  - `Offers()`: what can be rented, each offer a provider's type at a location with its GPU, its memory and its price;
  - `Rent(offer, machineName, startupScript, diskBytes)`;
  - `Read(machine)`;
  - `Release(machine)`;
  - `Machines()`.

  No provider's API, type name or status word crosses it. Each adapter does its provider's mechanics: Verda's startup
  script made and deleted with the machine, an OpenStack cloud's cloud-init. A second provider is one more adapter,
  never a change to the aggregate, the events, the schemas or market-pm.
- **A rent is idempotent by its name.** A machine's name is made from its Windlet id. An adapter first looks for a
  machine of that name and adopts it, so a redelivered command, or one whose provider call timed out after the provider
  made the machine, never rents a second one.
- **A release takes everything the rent made:** the machine, its disks, its script. Each step is tried on its own and
  retried, and what could not go is named in the log for a person. `reconcile-machines` releases every machine of ours
  the provider holds and the stream does not, once older than the command's `GraceSeconds`, so a rent that did not hear
  back is left for its retry to adopt. What a rent left with no machine (a disk, a script) is listed under the machine's
  name with no id, and goes the same way.
- **A provider answers one of three ways** (ARCHITECTURE.md):
  - accepted is the fact;
  - refused for good (no capacity, a refused type) is a failure event, since market-pm and the order wait on it;
  - transient appends nothing, so the command can come again.
- A machine is rented on demand, never spot (Windlet.Ui#30). The platform's spend is held by a daily budget and a maximum
  of machines per type, both platform settings that the edge and market-pm hold a rent to before it is sent.
- Every guard in an aggregate is a silent no-op: the edge refuses in words first. Facts are events on the machine's own
  stream (the aggregate `Renting`, keyed by the machine's Windlet id). An event's constructor mirrors its properties name for name, and an
  event on a stream is never changed, only versioned.
- Nothing a renter reads names a machine, a provider or a provider's id. A provider's id and price live on the fleet's
  events and the administrators' reads only.
- Credentials are each provider's own sealed secret, read by its adapter alone. A startup script holds a single-use
  enrolment: it reaches the provider and nothing else, never an event, a log or a read.
- Tests run on the fake provisioner, which holds offers and machines in memory. A real adapter is proven by its own lane
  on the testbed with the owner's credential: rent, enrol, release, and a create that timed out found and released
  (`Windlet.Api/testbed/e2e-fleet-rent.py` for Verda). An adapter's own mechanics are tested on a fake wire.
