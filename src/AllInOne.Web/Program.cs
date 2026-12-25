using AllInOne.Application;
using AllInOne.Application.Chat;
using AllInOne.Application.Tasks;
using AllInOne.Infrastructure;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using AllInOne.Web.Components;
using AllInOne.Web.Components.Account;
using AllInOne.Web.Data;
using AllInOne.Web.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseWindowsService();

builder.Services.AddApplication();
builder.Services.AddInfrastructure();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.Configure<Microsoft.AspNetCore.SignalR.HubOptions>(options =>
    options.MaximumReceiveMessageSize = 64 * 1024 * 1024);

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<IdentityRedirectManager>();
builder.Services.AddScoped<AuthenticationStateProvider, IdentityRevalidatingAuthenticationStateProvider>();

builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = IdentityConstants.ApplicationScheme;
        options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
    })
    .AddIdentityCookies();

builder.Services.Configure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, options =>
{
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    options.LoginPath = "/Account/Login";
    options.AccessDeniedPath = "/Account/AccessDenied";
});

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");
builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseSqlServer(connectionString));
builder.Services.AddDatabaseDeveloperPageExceptionFilter();

builder.Services.AddIdentityCore<ApplicationUser>(options =>
    {
        options.SignIn.RequireConfirmedAccount = false;
        options.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
        options.User.RequireUniqueEmail = true;
        options.Password.RequiredLength = 8;
    })
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddSignInManager()
    .AddDefaultTokenProviders();

builder.Services.AddSingleton<IEmailSender<ApplicationUser>, IdentityNoOpEmailSender>();
builder.Services.AddScoped<ITaskService, TaskService>();
builder.Services.AddScoped<IChatService, ChatService>();
builder.Services.AddSingleton<ChatBroadcaster>();
builder.Services.AddSingleton<PresenceTracker>();
builder.Services.AddSingleton<UnreadTracker>();
builder.Services.AddSingleton<TaskBoardNotifier>();
builder.Services.AddSingleton<MediaCompressor>();

var app = builder.Build();

await IdentitySeed.InitializeAsync(app.Services, app.Configuration);
using (var scope = app.Services.CreateScope())
{
    await scope.ServiceProvider.GetRequiredService<ITaskService>().EnsureSeedAsync();
}

await app.Services.GetRequiredService<UnreadTracker>().InitializeAsync();

if (app.Environment.IsDevelopment())
{
    app.UseMigrationsEndPoint();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

if (app.Configuration.GetValue("UseHttpsRedirection", false))
{
    app.UseHttpsRedirection();
}

app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.MapAdditionalIdentityEndpoints();

app.MapGet("/health", () => Results.Ok(new { status = "ok", app = "Expertex" }));

app.MapGet("/tasks/attachments/{id:guid}", async (Guid id, ITaskService tasks) =>
{
    var file = await tasks.GetAttachmentAsync(id);
    if (file is null)
    {
        return Results.NotFound();
    }

    return Results.File(file.Value.StoredPath, fileDownloadName: file.Value.Meta.FileName);
}).RequireAuthorization();

app.MapGet("/chat/attachments/{id:guid}", async (Guid id, IChatService chat) =>
{
    var file = await chat.GetAttachmentAsync(id);
    if (file is null)
    {
        return Results.NotFound();
    }

    return Results.File(file.Value.StoredPath, file.Value.Meta.ContentType, file.Value.Meta.FileName);
}).RequireAuthorization();

app.Run();
