# 0013: Legacy apps run on IIS Express with LocalDB until full IIS is needed

Date: 2026-11-25

## Context

Milestone 1 (issue #2) asks for the eShopModernizing MVC app "running on Windows/IIS with SQL Server" before the hand
migration, and lists "get a Windows environment" (Parallels or a cloud Windows box) as the first step.

GitHub's hosted Windows runner already has IIS Express and SQL Server Express LocalDB. The `Build legacy apps`
workflow in `quelvo-corpus` now uses them to run the four synthetic web apps and the eShop MVC app and send them real
requests (22 checks for eShop MVC, run 45603926880). No local Windows machine was needed.

What the substitute gives up:

- **IIS Express vs. IIS.** Same integrated pipeline, same `IHttpModule` and handler model, same `Web.config`
  `system.webServer` sections. Missing: application pools and their identities, Windows authentication
  as a real domain user, site bindings and certificates, recycling, and anything installed at server level
  (URL Rewrite, ARR, custom native modules).
- **LocalDB vs. SQL Server.** Same engine and T-SQL, so EF6, sequences, stored procedures and seed scripts
  behave the same. Missing: SQL authentication, real logins and permissions, linked servers, SQL Agent,
  Service Broker, Full-Text Search, and server-level settings.

## Decision

- **IIS Express with LocalDB counts as "running" for corpus apps** in Milestone 1: the hand migrations, building and
  testing the recorder, and replay development.
- **Full IIS and SQL Server become required** at the first of these:
  - a client engagement (their app runs where it really runs);
  - a replay or confidence result published as evidence, including the eShopModernizing case study;
  - an app that depends on something in the "missing" lists above.
- A local Windows machine is optional until then. It is useful for interactive debugging and for recording sessions
  by hand, but nothing in the milestone waits on it.

## Consequences

- The hand migration of eShop MVC can start now, on macOS. The legacy side is the CI smoke run, and the migrated app
  is done when the same 22 checks pass against it.
- Results from the substitute must say so. Every write-up of a legacy run names IIS Express and LocalDB, until a full
  IIS run replaces it.
- Behaviour that only full IIS shows (app pool identity, Windows auth, server-installed modules) goes unseen in the
  corpus. The synthetic apps avoid it, and eShop does not use it.
- The "Windows CI job that runs a legacy app and a replay" item under Prove can use the same hosted setup.
