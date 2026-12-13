# WCF clients: calling SOAP services

## Detect

- `Service References/<Name>/Reference.cs` files: generated proxies deriving from `System.ServiceModel.ClientBase<T>`,
  with `[ServiceContract]` interfaces.
- `ChannelFactory<T>`, `EndpointAddress`, `BasicHttpBinding` and the like in the app's own code.
- `<system.serviceModel><client><endpoint>` in `web.config` or `app.config`.
- After the TFM bump: CS0234 for `ServiceContractAttribute`, `MessageContractAttribute`, `ClientBase<>` and the rest in
  `System.ServiceModel`.
- Not this recipe: services the app hosts (`.svc`, `ServiceHost`; see [wcf-to-corewcf](wcf-to-corewcf.md)), and WCF
  Data Services (OData) references, which use `System.Data.Services.Client`.

## Steps

1. `namespace-packages` adds `System.ServiceModel.Http` 10.1.0 (it brings `System.ServiceModel.Primitives`) to a
   project whose code uses `System.ServiceModel` ([ADR 0174](../docs/decisions/0174-wcf-clients-in-scope-servers-later.md)).
   Add `System.ServiceModel.NetTcp` by hand for `netTcpBinding`.
2. `wcf-client-config-constructors` removes the proxy constructors that read the endpoint from config: the
   parameterless one and those taking an endpoint configuration name.
3. Every call site that used one now fails to compile. Give it a binding and an address:
   `new XClient(new BasicHttpBinding(BasicHttpSecurityMode.Transport), new EndpointAddress(configuration["..."]))`.
   Copy the binding's settings from the `<binding>` the endpoint named (`bindingConfiguration`): security mode,
   `maxReceivedMessageSize`, timeouts. Keep the address in `appsettings.json`, one value per environment, as the
   endpoint was per `Web.config` transform.
4. Close or abort each client as before. `ClientBase<T>` still implements `IDisposable` and still throws from
   `Dispose` on a faulted channel. (From WCF's documented behavior; not yet seen in a real app.)

## Gotchas

- The parameterless proxy constructor compiles on .NET 10 and throws `PlatformNotSupportedException: Configuration
  files are not supported.` when the proxy is created. That's why the codemod removes it.
- The `<binding>` settings are easy to lose. The defaults differ from what the config said: a 64 KB
  `maxReceivedMessageSize`, 1-minute timeouts, and no security. A large response then fails at run time with a quota
  error, not at build time. (From WCF's documented defaults; not yet seen in a real app.)
- Endpoint behaviors and client credentials set in config (`<behaviors>`, `<clientCredentials>`) have to move to code
  too (`client.Endpoint.EndpointBehaviors`, `client.ClientCredentials`).
- The WCF client packages are versioned apart from the runtime (10.1.0, not 10.0.16).

## Verify

- `dotnet build`: no CS0234 in `System.ServiceModel`, and no CS1503 or CS1729 on proxy constructors.
- Replay pages that call the service with a stub for it (`quelvo replay --stubs`), one route per operation with
  `"soapAction"` ([ADR 0175](../docs/decisions/0175-stub-routes-match-soap-actions.md)): both apps must call the same
  operations and print the same answers.
