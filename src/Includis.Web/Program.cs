using Includis.Application;
using Includis.Web.Api;
using Includis.Web.Backend;
using Includis.Web.Components;
using Includis.Web.Setup;

var builder = WebApplication.CreateBuilder(args);

// Einmalige Übernahme der JSON-Ablage in die Datenbank: dotnet Includis.Web.dll import-files <Ordner>
if (args is ["import-files", var importDirectory, ..])
{
    DataImport.Run(builder.Configuration, importDirectory);
    return;
}

// Als Windows-Dienst bzw. hinter IIS lauffähig; unter Linux als systemd-Dienst oder Container.
builder.AddIncludis();
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents()
    .AddInteractiveWebAssemblyComponents()
    .AddAuthenticationStateSerialization(o => o.SerializeAllClaims = true);

var app = builder.Build();
app.SeedIncludis();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

// Fachliche Fehler der API als 400 mit Meldung statt 500.
app.Use(async (context, next) =>
{
    try
    {
        await next(context);
    }
    catch (IncludisException ex) when (context.Request.Path.StartsWithSegments("/api") && !context.Response.HasStarted)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new Includis.Contracts.ApiError(ex.Message));
    }
    catch (Includis.Web.Backend.ForbiddenException ex) when (context.Request.Path.StartsWithSegments("/api") && !context.Response.HasStarted)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new Includis.Contracts.ApiError(ex.Message));
    }
});

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

// Die API antwortet mit ihrem eigenen Statuscode, nie mit der Fehlerseite.
app.Use((context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api")
        && context.Features.Get<Microsoft.AspNetCore.Diagnostics.IStatusCodePagesFeature>() is { } pages)
    {
        pages.Enabled = false;
    }

    return next(context);
});
app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapAccountEndpoints();
app.MapIncludisApi();
app.MapBackend();
app.MapMcp();
DocumentLinks.Map(app);
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddInteractiveWebAssemblyRenderMode()
    .AddAdditionalAssemblies(typeof(Includis.Web.Client._Imports).Assembly);

app.Run();

/// <summary>Für Integrationstests.</summary>
public partial class Program;
