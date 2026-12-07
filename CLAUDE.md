# CLAUDE.md

How Windlet is built and shipped is [`Windlet.Api/SDLC.md`](https://git.dotquant.io/amarcode-studios/Windlet.Api/src/branch/main/SDLC.md), the one lifecycle of the
Windlet repositories, with the local testbed `Windlet.Api/TESTBED.md`; this repository's own rules are
[`.github/instructions/general.instructions.md`](.github/instructions/general.instructions.md). Read both before changing anything, and keep them the current rule when a change moves the process. What the component is and how to
run it is [`README.md`](README.md). In short:

- Every change is made on `main`, one commit per piece of work, the subject one plain sentence saying what changed and
  why, with no type prefix; the one prefix is `Review:` on a commit that answers the review. Commits end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. No branch,
  no pull request. Open work is an issue in Windlet.Ui on git.dotquant.io (worked with
  `python C:/code/deploy-local/forgejo_issue.py --repo Windlet.Ui`, Windlet.Api/SDLC.md section 1), never a plan
  file or a `TODO`.
- Three gates before every push, in this order: the local gate, `scripts/gate.ps1` (or `scripts/gate.sh`), builds and
  tests in Release and must end in `GATE GREEN`; the testbed's lanes for this repository (`Windlet.Api/TESTBED.md`);
  then the review, `/windlet-review`, every finding fixed on `main` with a test or set aside with its reason. The gates
  run again on the head that is pushed.
- The fleet is the machines rented from GPU providers behind Windlet's fleet (amarcode-studios/Windlet.Ui#30): a processing
  component, its aggregate `Renting` under the category `WindletFleet`, its queue `sbq-windlet-fleet`. A command is a
  schema under `src/Adapter/Schemas/<command>/1.0/` with `x-scope: platform` (market-pm's, through the edge), a command
  class, a mapper, a handler in the Worker, a payload sample and a test that drives it through the Worker and reads the
  events. Every guard in an aggregate is a silent no-op; the edge refuses in words first. An event's constructor mirrors
  its properties name for name; an event on a stream is never changed, only versioned.
- Every provider is behind the `Provisioner` seam, in Windlet's words: no provider's API, machine type or word crosses
  it, and a second provider is one more adapter, never a change to the aggregate, the events or market-pm. Tests run on
  the fake provisioner, never a provider.
- No clock and no view: when to rent, release or reconcile is a command of market-pm (Windlet.ProcessManagers), and the
  read model is the Synchroniser's (`Windlet.Api/ARCHITECTURE.md`).
- No secret in any file: the store, the broker and each provider's credentials come from the environment or from the
  placeholders in `appsettings.Development.json`, a provider's credential a sealed secret in production, never in an
  event, a log or a read; a startup script carries a single-use enrolment and is never recorded. No release and no
  version bump unasked.
