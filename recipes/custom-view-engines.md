# Custom MVC 5 view engines and view infrastructure

## Detect

- Classes implementing `IViewEngine` or deriving from `VirtualPathProviderViewEngine`, `RazorViewEngine` or
  `BuildManagerViewEngine`; uses of `ViewEngineResult`, `ViewEngines.Engines`, `IViewDataContainer`, `ViewContext`
  built by hand.
- A `VirtualPathProvider` that serves views from modules, themes or a database.
- Build errors CS0246 for those types.

## Steps

1. Write down what the engine decides: which folders it searches (themes, modules, areas), in what order, and
   whether views come from somewhere other than disk.
2. **Search order only:** keep `RazorViewEngine` and add an `IViewLocationExpander` that returns the same location
   formats, in the same order, from `context.Values` (theme, module).
3. **Views from modules:** load each module as an application part (Razor class library or
   `CompiledRazorAssemblyPart`), or point `MvcRazorRuntimeCompilationOptions.FileProviders` at the module folders.
4. **Views from a database or other store:** implement an `IFileProvider` for it and add it to the runtime
   compilation file providers. Mark that as a review point for a human.
5. Code that builds a `ViewContext` to render a view to a string: use `ICompositeViewEngine.FindView` and render into
   a `StringWriter` with a `ViewContext` built from the current `ActionContext`.

## Gotchas

- ASP.NET Core caches view lookups by the expander's `Values`: a theme or module that isn't in `Values` gets
  another theme's view from the cache.
- Precompiled and runtime-compiled views differ: a view added at run time is only found with runtime compilation.
- `.aspx`/`.ascx` views (the Web Forms view engine) have no ASP.NET Core engine: see
  [webforms-to-razor-pages](webforms-to-razor-pages.md).

## Verify

- Replay pages under every theme and module: the same view, partials and layout must render.
- A test that asks the engine for each overridden view and checks the path it found.
