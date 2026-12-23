using JiraTimeline.Hosting;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
if (builder.Environment.IsDevelopment())
{
    builder.Host.UseDefaultServiceProvider(options =>
    {
        options.ValidateScopes = true;
        options.ValidateOnBuild = true;
    });
}

builder.AddTimeline();

await using WebApplication app = builder.Build();
_ = app.Services.GetRequiredService<AdminCredentials>();
ForwardedHeadersOptions proxy = app.Services.GetRequiredService<ForwardedHeadersOptions>();
if (proxy.ForwardedHeaders != Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.None)
{
    app.UseForwardedHeaders(proxy);
}
app.UseExceptionHandler(error => error.Run(async context =>
{
    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
    await context.Response.WriteAsJsonAsync(new { success = false, message = "Ошибка сервера. Проверьте журнал сайта." });
}));
app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
JiraWebhook.Map(app);
app.MapHub<ReportHub>("/hubs/report", options => options.CloseOnAuthenticationExpiration = true);
app.MapGet("/", (HttpContext context) => Results.LocalRedirect(context.Request.PathBase + "/dashboard"));
app.MapRazorPages();
await app.RunAsync();
