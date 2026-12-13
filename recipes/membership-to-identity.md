# Membership/Role providers to ASP.NET Core Identity

## Detect

- `<membership>`, `<roleManager>`, `<profile>` sections in `web.config`.
- `Membership.ValidateUser`, `Roles.IsUserInRole`, `SqlMembershipProvider`, `aspnet_*` tables.
- Also covers ASP.NET Identity 2 (`Microsoft.AspNet.Identity.*`, OWIN cookie middleware) with a shorter path.

## Steps

1. Inventory the user store: schema, password format (hashed/encrypted/clear), salt, roles, profile data.
2. Add ASP.NET Core Identity and map or migrate the user and role tables.
3. Keep existing passwords working with a custom `IPasswordHasher` that verifies the legacy format and rehashes on next login.
4. Replace `Membership.*`/`Roles.*` calls with `UserManager`/`SignInManager`/`RoleManager`.
5. Combine with [forms-auth-to-cookie-auth](forms-auth-to-cookie-auth.md) for the sign-in cookie.

## Gotchas

- Legacy password hashes are not compatible; without a compatibility hasher every user must reset their password.
- Membership passwords stored *encrypted* depend on the machine key.
- Lockout, password rules and "is approved" semantics differ and change login behavior subtly.
- This is a data migration as well as a code change: plan and rehearse it against a DB snapshot.

## Verify

- Replay login with recorded (test) accounts against both apps on the same DB snapshot.
- Compare role-protected pages for users in different roles.
- Integration tests for login, lockout and role checks.
