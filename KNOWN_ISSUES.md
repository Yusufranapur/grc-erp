# KNOWN_ISSUES.md — G&R Enterprise ERP V2.1

> Open bugs, pending enhancements, technical debt, planned improvements. Update as items are found/fixed.
> Companions: [PROJECT_STATUS.md](PROJECT_STATUS.md) · [CHANGELOG.md](CHANGELOG.md)

_Last updated: 2026-07-09 (after the cost-control redesign + Quotation Cost Sheet went live)_

## ⚙️ USER-ACTION items (configuration, not code)
| # | Priority | Item | What to do |
|---|---|---|---|
| U1 | Medium | Prod projects have no budgets | ~~Blocked all money documents~~ **Since the 2026-07-09 cost-control redesign, no-budget projects are NOT blocked** — costs post, the PM gets an alert, and the cost ledger flags the rows "unbudgeted". Still enter quotation line costs (budget auto-seeds on win) or create budgets in the Hub so overrun control (Block @ cost-center level, 80% warnings) can work. Cost-to-cost jobs: set the project's Cost control to **Track** (Hub → Edit, admin-only). |
| U2 | Medium | Internal PDF copies invisible | Grant `InternalDocs.Read` to the roles that should see Internal Company Copies (Settings → Roles), then those users re-login. |
| U3 | Low | Turnstile CAPTCHA is OFF | Deployed but disabled. Create the site in the Cloudflare dashboard (Turnstile → cms.mashayeikhconstruction.com), paste the keys in Company & Branding, tick Enable. |
| U4 | ~~Low~~ Done | ~~Microsoft sign-in is OFF~~ | **Corrected 2026-07-10 audit: Microsoft SSO is actually ON and fully configured on prod** (tenant + client ID + secret set). Confirm the Azure app redirect URIs point at cms.mashayeikhconstruction.com. |
| U6 | 🟠 Governance | Super-admin over-provisioning | **Partly actioned 2026-07-10** — abdallah demoted to Project Manager, mkorany's 7 roles trimmed to Admin+Finance Manager. **4 super-admins remain by owner choice** (admin, talghanim, Mubarak, mkorany) — SoD is still advisory for those 4. Revisit if tighter control is wanted. Affected users must re-login (perms are baked into the JWT). |
| U5 | Low | Browser refresh after today | Users should Ctrl+F5 once to pick up `crud.js?v=95` / `hub.js?v=40` (cost sheet, cost-control selects, custody forms, void actions). |

## 🕐 Consciously-DEFERRED technical items (no open exploit; each has a rationale)
| # | Severity | Item | Notes |
|---|---|---|---|
| D1 | ~~Medium~~ ✅ Done | ~~No optimistic concurrency (RowVersion) on documents~~ | **DEPLOYED TO PROD 2026-07-10** — RowVersion round-trip + friendly 409-on-conflict on 13 aggregates (crud.js v=101 auto-sends the token; DbExceptionMiddleware maps the conflict; EN/AR). Legacy/no-token callers fall back to last-writer-wins. Not yet covered: hub.js edit paths (Project header) and custom pages (Site Survey, Custody forms) — extend on request. |
| D2 | ~~Low~~ Fixed on dev | ~~Off-PO vendor-invoice lines have no direct-purchase ceiling~~ | **DEPLOYED TO PROD 2026-07-10** — vendor-invoice submit caps Σ off-PO extra lines at `Procurement.DirectPoCeiling`. |
| D3 | ~~Low~~ Fixed on dev | ~~Approval decisions lack IP/UserAgent on their audit rows~~ | **DEPLOYED TO PROD 2026-07-10** — ApprovalDecision rows carry IP/UA (migration `DecisionClientContext`). |
| D4 | ~~Low~~ Fixed on dev | ~~Export / print / download not audited~~ | **DEPLOYED TO PROD 2026-07-10** — EgressAuditMiddleware logs every PDF render / report XLSX / file download. Client-side list CSV exports remain unlogged (browser-built from data already served). |
| D5 | Low | Sales funnel (Inquiry/BOQ/Estimation/Quotation) not project-scoped | Visible to any holder of the module's Read permission (pre-project docs). Scope only with a dedicated Sales-role design. |
| D6 | ~~Low~~ Fixed on dev | ~~Estimation has no approval workflow~~ | **DEPLOYED TO PROD 2026-07-10** — optional Submit→Approve/Return maker-checker (SoD, edit locks, approval stamp, EN/AR row actions). |
| D7 | Low | Milestone weightage is informational | The WBS roll-up is the single physical-progress writer (P5 policy); milestones are date/status markers only. |
| D8 | Info | Custody expenses cannot be voided | By design: custody cash physically left the drawer — corrections flow through returns/settlement, not ledger reversal. |
| D9 | Low | Microsoft sign-in multi-tenant hardening | Single-tenant assumptions; harden before opening to external tenants. |
| D10 | Info | Notification-bell upgrade dormant | Categories/priority/Archived tab built (controller + `Notification.IsArchived` shipped) but UI reverted per user; re-enable on request. |

## 🌍 Arabic / RTL localization (UI-only)
| # | Severity | Item | Notes |
|---|---|---|---|
| L1 | Low | `ar.json` dictionary long tail | Rare labels fall back to English gracefully; extend over time. |
| L2 | Medium | Backend notification text stored in English | Store message key + params and translate on render to localize the bell/emails. |
| L3 | Medium | Print / PDF not Arabic-RTL | Polished Arabic PDF needs RTL page setup + an Arabic-capable embedded font (QuestPDF). |
| L4 | Low | Charts partial RTL | Axis mirroring not done; numbers are LTR anyway. |

## 💡 Enhancement backlog (nice-to-have)
| # | Item | Notes |
|---|---|---|
| E1 | Visual Gantt / critical path | Scheduling REST (dependencies, baselines, WBS roll-up) exists; the visual Gantt UI is pending. |
| E2 | Fuzzy item-library similarity | `/items/similar` is containment-based; trigram/Levenshtein would catch typos. |
| E3 | EAC unbudgeted-spend isolation | `EAC = max(Budget, Actual+Committed)` is standard; isolating unbudgeted spend is an accounting-policy choice. |
| E4 | Soft-deleted project tombstone purge | Reverse-approval leaves hidden tombstones (no dangling FKs); optional periodic purge. |
| E5 | Bulk approval in the Approval Center | Approve several pending requests at once. |

## ✅ Resolved since the last revision of this file (2026-07-02 → 2026-07-08)
- Refresh token → HttpOnly `SameSite=Strict` cookie (was B6) · legacy custody module fully removed (was B4) · document binary upload/download shipped (was G3) · SMTP configured, encrypted at rest, prod delivery tested (was G4) · custody + client invoices engine-routed (was G5) · **cost-reversal writer built — Void on 5 doc types** (was A6) · Item Library deployed (was I1–I4) · default passwords rotated on prod (was A8; dev test creds remain dev-only) · security headers/CSP, password reset, Turnstile, Activity Center, PDF audiences, Kuwait timezone, delegations, approval limits, project state machine — all shipped (see CHANGELOG).
