# First Real Project End-to-End — Supervised Production Run

_Created 2026-07-10. Purpose: exercise the money-out chain on production with REAL business data for the first time (until now it was only proven on dev test data). Claude verifies each stage read-only from the database and runs a full integrity sweep at the end — your team performs the actual business actions in the app at https://cms.mashayeikhconstruction.com._

## Cast (recommended, uses real segregation of duties)
| Role | User | Does |
|------|------|------|
| Maker (PM) | **rajifaraj** | Raises MR/PO, records delivery, enters vendor invoice, records expenses, raises client invoice |
| Checker (Finance) | **mkorany** | Approves POs/invoices/payments (raji's approval manager — he gets the email/push) |
| Owner oversight | admin / Mubarak / talghanim | Watch the Executive Dashboard + Approvals Register |

## Pick the project
Any of the 4 live ones — suggested: whichever has real purchasing happening next (PRJ-00009…12 all have budgets). Use REAL numbers throughout; this is live books, not a test.

## Prerequisite (one-time)
- [ ] **Add your real vendor** (Procurement → Vendors → Add): name, CR/contact, payment terms. _Prod currently has zero vendors._

## The chain — 10 stages
After any stage (or at the end), tell Claude "check now" — each stage has a read-only DB verification.

1. **Material Request** (raji): Procurement → Material Requests → Add for the project, list what's being bought → Submit. mkorany approves from the bell/Approval Center.
2. **Purchase Order** (raji): create the PO from the MR (link it), real vendor + real prices → Submit. Under 5,000 KD = one approval step; over = two. *(POs above 1,000 KD must trace to the approved MR — that's the direct-purchase ceiling working.)*
3. **Goods Receipt** (site: raji or abdallah): when material arrives, record the GRN against the PO with actually-received quantities → a SECOND person confirms it (maker-checker). Stock/quantities only become invoiceable after confirmation.
4. **Vendor Invoice** (raji): enter the supplier's invoice from the PO ("From PO" copies remaining quantities). The 3-way match caps it at received quantities. mkorany approves → the budget gate + cost ledger fire here.
5. **Vendor Payment** (finance): record the payment against the vendor invoice → dual approval.
6. **Expenses / petty spend** (anyone assigned): any site expense on the project → approval → cost ledger.
7. **Progress** (raji): update WBS task % complete (single progress writer) — this drives CPI/EAC.
8. **Client Invoice** (raji/finance): bill the client per contract → dual approval → send the Client Copy PDF (or a secure share link).
9. **Client Payment** (finance): record the collection when it lands → dual approval.
10. **Watch the intelligence work**: Project Hub (budget vs committed vs consumed, pending exposure), Executive Dashboard (projects-at-risk), Approvals Register (who approved what, now with IP), Activity Center (including the new Egress entries for every PDF/download).

## What Claude verifies after each stage (read-only SQL)
Approval request routed + decided by the right people (SoD respected, decision rows carry IP/UA) · commitment/consumption posted once to the correct cost code & cost center (idempotency) · budget-vs-actual reconciles in the Hub numbers · GRN-capped invoicing held · notifications/emails/push dispatched · no orphan rows anywhere.

## At the end
Claude re-runs the full stabilization integrity sweep against real money data and reports the result — the last open recommendation from PRODUCTION_READINESS_REPORT.md.

## Safety
Everything in the chain is reversible through the system itself (Void reverses posted costs; returns/settlement for custody). No SQL surgery is planned or needed. Backups run before every deploy; latest: `predeploy_20260710_auditbatch`.
