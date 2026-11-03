# Windlet.Fleet

Rents and releases the GPU machines behind Windlet's fleet, from GPU providers, so a machine is held only while an order
needs it (behavioralstate/spec#130). It is a processing component: it consumes commands from `sbq-windlet-fleet`, calls
a provider through the `Provisioner` seam inside each handler, and appends events under `WindletFleet`. When to rent,
release or reconcile is market-pm's decision (Windlet.ProcessManagers).

## Where it stands

- **Providers:** Verda is the first, on demand during beta; a second provider is one more adapter behind the same seam.
- **The design:** spec#130's issue holds it whole: the decisions, the seam, and what Sudio's use of Verda taught.
- **The code:** not built yet. The rules every change is held to are
  [`.github/instructions/general.instructions.md`](.github/instructions/general.instructions.md).
- **The lifecycle:** shared with every Windlet repository, `Windlet.Api/SDLC.md`.
