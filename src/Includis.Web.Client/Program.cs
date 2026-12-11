using Includis.Client;
using Includis.Contracts;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);

// Anmeldung: Das Web-Frontend läuft auf derselben Website wie das Backend und nutzt dessen Anmelde-Cookie.
// Der Anmeldestand kommt beim Laden vom Server mit (kein Token im Browser).
builder.Services.AddAuthorizationCore();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddAuthenticationStateDeserialization();

// Alle Fachfunktionen über die API; dieselben Schnittstellen erfüllt im Server das Backend direkt.
builder.Services.AddSingleton<ITokenStore, MemoryTokenStore>();
builder.Services.AddScoped(sp => new HttpClient(new TokenHandler(sp.GetRequiredService<ITokenStore>()) { InnerHandler = new HttpClientHandler() })
{
    BaseAddress = new Uri(builder.HostEnvironment.BaseAddress),
});
builder.Services.AddScoped<IncludisClient>();
builder.Services.AddScoped<IShopfloorApi>(sp => sp.GetRequiredService<IncludisClient>());
builder.Services.AddScoped<IMaterialApi>(sp => sp.GetRequiredService<IncludisClient>());

await builder.Build().RunAsync();
