# Controller discovery differs

## Detect

- A public class deriving from `Controller` (or `ApiController`) whose name does not end in "Controller", such as
  `CatalogController2`. MVC 5 never used it; ASP.NET Core does.
- The reverse: a public, non-abstract class whose name ends in "Controller" but is not an MVC controller (a helper,
  a "controller" in another sense). ASP.NET Core treats it as one by its name alone. (From ASP.NET Core's discovery
  rules; not yet seen in a real app.)
- `quelvo scan` flags the first case as QV2008. There is no rule for the reverse yet.

## Steps

1. For each class found, decide with the owner whether its URLs should stay dead (the legacy behaviour) or come
   alive (a behaviour change).
2. To keep legacy behaviour, mark it `[NonController]`. The `non-controller` codemod does this for every
   controller-derived class without the suffix; remove the attribute where the owner wants it live.
3. To make it live on purpose, rename it with the suffix and record the change.

## Gotchas

- Nothing fails at compile time or at startup. In eShop MVC, `CatalogController2` carries `[Route("api")]`: after
  migration `/api` answered `200` with JSON instead of `404`, and set a session cookie.
- Attribute routes on such classes are where the surprise lands: a dead route in MVC 5 becomes a live one.

## Verify

- Replay the URLs the class's routes describe; legacy answers 404 for them.
- List the migrated app's endpoints at startup and compare them with the legacy route table.
