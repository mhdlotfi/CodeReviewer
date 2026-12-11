using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using CodeReviewer.Web.Services.Agentic;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace CodeReviewer.Web.Services;

public interface ILocalDevelopmentOperator
{
    ClaimsPrincipal Read();
}

public sealed class LocalDevelopmentOperator(IConfiguration config):ILocalDevelopmentOperator
{
    public ClaimsPrincipal Read()
    {
        var verified=EngineeringKnowledgeSetup.LocalOwner(config);
        // Retain the existing operator's repository identity; local login grants no Admin role.
        return new(new ClaimsIdentity(verified.Claims.Where(c=>c.Type==ClaimTypes.PrimarySid),"LocalDbOwner"));
    }
}

public static class LocalDevelopmentAuthentication
{
    public const string Scheme="DevelopmentLocal";
    public static bool Enabled(IConfiguration config)=>config.GetValue<bool>("DevelopmentAuthentication:Enabled");
    public static bool IsLocal(HttpContext http)=>
        http.Connection.RemoteIpAddress is {} remote && IPAddress.IsLoopback(remote)
        && http.Connection.LocalIpAddress is {} local && IPAddress.IsLoopback(local)
        && (http.Request.Host.Host.Equals("localhost",StringComparison.OrdinalIgnoreCase)
            || IPAddress.TryParse(http.Request.Host.Host.Trim('[',']'),out var host) && IPAddress.IsLoopback(host))
        && !http.Request.Headers.ContainsKey("Forwarded") && !http.Request.Headers.Keys.Any(h=>h.StartsWith("X-Forwarded-",StringComparison.OrdinalIgnoreCase));

    public static bool Add(IServiceCollection services,IConfiguration config,IHostEnvironment environment)
    {
        if(!Enabled(config))return false;
        if(!environment.IsDevelopment())throw new InvalidOperationException("ورود محلی فقط در محیط Development مجاز است.");
        services.AddSingleton<ILocalDevelopmentOperator,LocalDevelopmentOperator>();
        services.AddAuthentication(Scheme).AddCookie(Scheme,options=>
        {
            options.Cookie.Name="CodeReviewer.Development";options.Cookie.HttpOnly=true;
            options.Cookie.SameSite=SameSiteMode.Strict;options.Cookie.SecurePolicy=CookieSecurePolicy.SameAsRequest;
            options.LoginPath="/account/development-login";options.ExpireTimeSpan=TimeSpan.FromHours(8);options.SlidingExpiration=false;
            options.Events.OnRedirectToLogin=context=>
            {
                if(context.Request.Path.StartsWithSegments("/api"))context.Response.StatusCode=401;
                else context.Response.Redirect("/account/development-login");
                return Task.CompletedTask;
            };
            options.Events.OnValidatePrincipal=context=>
            {
                try
                {
                    if(!IsLocal(context.HttpContext) || context.Principal?.IsInRole("Admin")==true
                        || RepositoryAccessStore.Actor(context.Principal!)!=RepositoryAccessStore.Actor(context.HttpContext.RequestServices.GetRequiredService<ILocalDevelopmentOperator>().Read()))
                        context.RejectPrincipal();
                }
                catch(UnauthorizedAccessException){context.RejectPrincipal();}
                return Task.CompletedTask;
            };
        });
        return true;
    }

    public static void Map(WebApplication app)
    {
        if(!Enabled(app.Configuration))return;
        if(!app.Environment.IsDevelopment())throw new InvalidOperationException("ورود محلی فقط در محیط Development مجاز است.");
        app.MapGet("/account/development-login",(HttpContext http,IAntiforgery antiforgery)=>
        {
            if(!IsLocal(http))return Results.StatusCode(403);
            http.Response.Headers.CacheControl="no-store";
            var tokens=antiforgery.GetAndStoreTokens(http);var encode=HtmlEncoder.Default;
            return Results.Content($"""
                <!doctype html><html lang="fa" dir="rtl"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
                <title>ورود محلی | بازبین کد</title><body style="font-family:Tahoma,sans-serif;max-width:640px;margin:80px auto;padding:24px;line-height:2">
                <h1>ورود محلی محیط توسعه</h1><p>ورود به فضای کار این دستگاه با هویت اپراتور Windows و دسترسی‌های ثبت‌شدهٔ او به مخزن.</p>
                <form method="post" action="/account/development-login">
                <input type="hidden" name="{encode.Encode(tokens.FormFieldName)}" value="{encode.Encode(tokens.RequestToken!)}">
                <button type="submit" style="padding:12px 24px;font:inherit">ورود به فضای کار محلی</button></form><a href="/">بازگشت</a></body></html>
                ""","text/html; charset=utf-8");
        }).AllowAnonymous();
        app.MapPost("/account/development-login",async (HttpContext http,IAntiforgery antiforgery,ILocalDevelopmentOperator identity)=>
        {
            if(!IsLocal(http))return Results.StatusCode(403);
            http.Response.Headers.CacheControl="no-store";
            try
            {
                await antiforgery.ValidateRequestAsync(http);
                var user=identity.Read();
                if(user.Identity?.IsAuthenticated!=true || user.IsInRole("Admin"))return Results.StatusCode(403);
                await http.SignInAsync(Scheme,user,new AuthenticationProperties{IsPersistent=false});
                return Results.LocalRedirect("/requests");
            }
            catch(AntiforgeryValidationException){return Results.BadRequest(new{Code="InvalidAntiforgeryToken"});}
            catch(UnauthorizedAccessException){return Results.StatusCode(403);}
        }).AllowAnonymous();
    }
}
