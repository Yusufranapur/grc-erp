# G&R Construction ERP — Development Standards

> These are binding standards for anyone (human or AI) building on this system. Read before starting any module, feature, upgrade, or fix.

## 1. Build complete working LOGIC — never a UI-only shell  *(standing rule, non-negotiable)*

When asked to create or upgrade **any** module, feature, or fix, deliver the **full working logic**, not just a screen with buttons. A permission or button that leads to a dead end (e.g. a "Create Invoice" form whose Project dropdown is empty) is worse than nothing.

For every piece of work, do all of this:

1. **Map the full workflow first** — who performs it, what they must see and pick, what data feeds every field, what happens on submit, and every downstream effect (approvals, ledgers, financials, reversals).
2. **Wire the real backend** — endpoints, validation, business rules, state transitions, calculations. No stubs, no placeholders.
3. **Populate every input from real, correctly-scoped data.** A dropdown must return usable options *for the intended user*. Verify against real roles/permissions/scoping — not just the super-admin (who bypasses scoping and hides the gap).
4. **Cover all cases and possibilities** — empty states, every permission/scope combination, edge amounts, approvals, rejections, reversals, concurrency.
5. **Test with the actual target user** (e.g. a non-admin like `rajifaraj`), reproducing their exact role/permissions — not only `admin`.
6. **Report the four impacts** for every change: **Code / Docs / Business-logic / Database.**

**Why this exists:** the recurring failure mode has been screens that look finished but don't hold together end-to-end — permissions granted but the action is impossible, or data that never loads. Every deliverable must actually *work* for the person who will use it.

## 2. Access control & data scoping

- **Server is the source of truth.** Every action is authorized server-side (`[HasPermission("Module.Action")]` + fail-closed fallback). UI hiding is convenience only.
- **Project membership scopes FIELD roles** (site engineer, supervisor, PM-of-project) to their assigned projects. **Central finance/procurement functions are cross-project** — a biller/finance user (Billing.* / Payments.*) works across ALL projects (see `IProjectScope.SeesAllProjects`). Keep this distinction when adding project-scoped modules.
- Permissions are role-based (union of a user's roles); super-admin bypasses all. Changes apply within seconds via the SPA's live-refresh, or on next login.

## 3. Environments & safety

- **Dev** = `http://localhost:5050` (run hidden via `Start-GRC-ERP-Hidden.vbs`). **Prod** = IIS `:8081`, DB `GRC_ERP_Prod`.
- Build and verify on **dev first**; deploy to **prod only with explicit approval**; always back up prod before a deploy or destructive change.
- Keep the project docs in sync (PROJECT_CONTEXT / BUSINESS_LOGIC / DATABASE_RULES / CHANGELOG).
