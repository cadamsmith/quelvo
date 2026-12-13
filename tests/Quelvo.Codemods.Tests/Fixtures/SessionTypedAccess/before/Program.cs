using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllersWithViews();
builder.Services.AddDistributedMemoryCache();
builder.Services.AddSession();

var app = builder.Build();
app.UseSession();
app.Use(async (context, next) =>
{
    context.Session.SetString("Crew", "Harbor watch");
    await next(context);
});
app.MapDefaultControllerRoute();
app.Run();
