using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Globalization;
using System.Text.Json.Serialization;
using WebApplicationPods.Data;
using WebApplicationPods.Infra;
using WebApplicationPods.Middlewares;
using WebApplicationPods.Models;
using WebApplicationPods.Payments;
using WebApplicationPods.Payments.Gateways;
using WebApplicationPods.Payments.Options;
using WebApplicationPods.Repositories;
using WebApplicationPods.Repository.Interface;
using WebApplicationPods.Repository.Repository;
using WebApplicationPods.Services;
using WebApplicationPods.Services.Interface;
using WebApplicationPods.Services.service;
using WebApplicationPods.Options;
using System.Security.Claims;

// ==========================================
// COMANDOS ADMINISTRATIVOS
// ==========================================

var provisionAdmin = args.Any(arg =>
    string.Equals(
        arg,
        "--provision-admin",
        StringComparison.Ordinal));

var recoverAdminMfa = args.Any(arg =>
    string.Equals(
        arg,
        "--recover-admin-mfa",
        StringComparison.Ordinal));

var administrativeCommand =
    provisionAdmin || recoverAdminMfa;

if (administrativeCommand && args.Length != 1)
{
    Console.Error.WriteLine(
        "Execute apenas um comando administrativo, " +
        "sem argumentos adicionais.");

    Environment.ExitCode = 1;

    return;
}

var builder = WebApplication.CreateBuilder(
    administrativeCommand
        ? Array.Empty<string>()
        : args);

// ==================== MODO LOCALHOST ====================
var LOCALHOST_ONLY = true;

// ==================== Cultura global pt-BR ====================
var ptBR = new CultureInfo("pt-BR");
ptBR.NumberFormat.NumberDecimalSeparator = ",";
ptBR.NumberFormat.CurrencyDecimalSeparator = ",";
CultureInfo.DefaultThreadCurrentCulture = ptBR;
CultureInfo.DefaultThreadCurrentUICulture = ptBR;

builder.Services.Configure<RequestLocalizationOptions>(opts =>
{
    opts.DefaultRequestCulture = new RequestCulture(ptBR);
    opts.SupportedCultures = new[] { ptBR };
    opts.SupportedUICultures = new[] { ptBR };
    opts.RequestCultureProviders = new IRequestCultureProvider[]
    {
        new QueryStringRequestCultureProvider(),
        new CookieRequestCultureProvider(),
        new AcceptLanguageHeaderRequestCultureProvider()
    };
});

// ==================== Logging ====================
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.AddDebug();

// ==================== MVC + JSON + AntiForgery ====================
builder.Services
    .AddControllersWithViews(options =>
    {
        options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
    })
    .AddJsonOptions(o =>
    {
        o.JsonSerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles;
        o.JsonSerializerOptions.WriteIndented = true;
    });

builder.Services.AddAntiforgery(o =>
{
    o.Cookie.Name = "Pods.AntiForgery";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Lax;
    o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    o.HeaderName = "RequestVerificationToken";
});

// ==================== Rate limiting de autenticação ====================
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    options.AddPolicy("ContaLogin", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromMinutes(2),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    options.AddPolicy("ContaRecuperacao", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(10),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});

// ==================== Authorization ====================
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("Admin", policy => policy.RequireRole("Admin"));
});

// ==================== EF Core ====================
builder.Services.AddDbContext<BancoContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DataBase")));

builder.Services.AddDbContext<TenantDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DataBase")));

// ==================== Identity ====================
// ==================== Identity ====================
builder.Services
    .AddIdentity<ApplicationUser, IdentityRole<int>>(options =>
    {
        // Política de senhas
        options.Password.RequiredLength = 12;
        options.Password.RequireDigit = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireUppercase = true;
        options.Password.RequireNonAlphanumeric = true;
        options.Password.RequiredUniqueChars = 4;

        // Configurações de usuário
        options.User.RequireUniqueEmail = false;
        options.SignIn.RequireConfirmedAccount = false;

        // Proteção contra tentativas de acesso
        options.Lockout.DefaultLockoutTimeSpan =
            TimeSpan.FromMinutes(15);

        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.AllowedForNewUsers = true;
    })
    .AddEntityFrameworkStores<BancoContext>()
    .AddDefaultTokenProviders();

// Validação periódica das sessões autenticadas
builder.Services.Configure<SecurityStampValidatorOptions>(
    options =>
    {
        options.ValidationInterval =
            TimeSpan.FromMinutes(5);

        options.OnRefreshingPrincipal = context =>
        {
            var principalAtual = context.CurrentPrincipal;
            var novoPrincipal = context.NewPrincipal;

            if (novoPrincipal == null)
                return Task.CompletedTask;

            // O método de autenticação deve vir da sessão,
            // e não de uma informação arbitrária do cadastro.
            foreach (var identity in novoPrincipal.Identities)
            {
                var claims = identity.FindAll("amr").ToArray();

                foreach (var claim in claims)
                {
                    identity.RemoveClaim(claim);
                }
            }

            var usuarioAtual = principalAtual?
                .FindFirst(ClaimTypes.NameIdentifier)?.Value;

            var novoUsuario = novoPrincipal
                .FindFirst(ClaimTypes.NameIdentifier)?.Value;

            // Preserva o método de autenticação somente
            // quando a sessão pertence ao mesmo usuário.
            if (!string.IsNullOrWhiteSpace(usuarioAtual) &&
                string.Equals(
                    usuarioAtual,
                    novoUsuario,
                    StringComparison.Ordinal) &&
                novoPrincipal.Identity is ClaimsIdentity novaIdentity)
            {
                if (principalAtual!.HasClaim("amr", "mfa"))
                {
                    novaIdentity.AddClaim(
                        new Claim("amr", "mfa"));
                }
                else if (principalAtual.HasClaim("amr", "pwd"))
                {
                    novaIdentity.AddClaim(
                        new Claim("amr", "pwd"));
                }
            }

            return Task.CompletedTask;
        };
    });


// ==================== Cookie Auth ====================
// ==================== Cookie Auth ====================
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.HttpOnly = true;
    options.Cookie.Name = "Pods.Auth";
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy =
        CookieSecurePolicy.SameAsRequest;

    options.LoginPath = "/Conta/Login";
    options.AccessDeniedPath = "/Conta/AcessoNegado";

    options.ExpireTimeSpan = TimeSpan.FromHours(2);
    options.SlidingExpiration = true;
    options.ReturnUrlParameter = "ReturnUrl";

    // Preserva os eventos originais do Identity.
    // Personaliza somente o redirecionamento de login.
    options.Events.OnRedirectToLogin = context =>
    {
        if (IsApiOrAjax(context.Request))
        {
            context.Response.StatusCode =
                StatusCodes.Status401Unauthorized;

            return Task.CompletedTask;
        }

        context.Response.Redirect(context.RedirectUri);

        return Task.CompletedTask;
    };

    // Personaliza o redirecionamento de acesso negado.
    options.Events.OnRedirectToAccessDenied = context =>
    {
        if (IsApiOrAjax(context.Request))
        {
            context.Response.StatusCode =
                StatusCodes.Status403Forbidden;

            return Task.CompletedTask;
        }

        context.Response.Redirect(context.RedirectUri);

        return Task.CompletedTask;
    };

    static bool IsApiOrAjax(HttpRequest request)
    {
        if (request.Headers.TryGetValue(
                "X-Requested-With", out var value) &&
            string.Equals(
                value.ToString(),
                "XMLHttpRequest",
                StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var accept = request.Headers.Accept.ToString();

        if (!string.IsNullOrWhiteSpace(accept) &&
            accept.Contains(
                "application/json",
                StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return request.Path.StartsWithSegments("/api");
    }
});


// ==================== Sessão ====================
builder.Services.AddDistributedMemoryCache();
builder.Services.AddSession(options =>
{
    options.IdleTimeout = TimeSpan.FromMinutes(20);
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
    options.Cookie.Name = "SitePods.Session";
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;

    // localhost: não definir Domain
});

// ==================== HttpContext + Serviços ====================
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IStoreUrlBuilder, StoreUrlBuilder>();

builder.Services.AddHttpClient<ICepService, CepService>(client =>
{
    client.BaseAddress = new Uri("https://viacep.com.br/ws/");
    client.DefaultRequestHeaders.Add("Accept", "application/json");
});

// ==================== Pagamentos ====================
builder.Services.Configure<PaymentsOptions>(builder.Configuration.GetSection("Payments"));

builder.Services.AddHttpClient<MercadoPagoGateway>(http =>
{
    http.BaseAddress = new Uri("https://api.mercadopago.com/");
});

builder.Services.AddScoped<StripeGateway>();
builder.Services.AddScoped<PixManualGateway>();

builder.Services.AddScoped<Func<string, IPaymentGateway>>(sp => provider =>
{
    if (provider.Equals("MercadoPago", StringComparison.OrdinalIgnoreCase))
        return sp.GetRequiredService<MercadoPagoGateway>();
    if (provider.Equals("Stripe", StringComparison.OrdinalIgnoreCase))
        return sp.GetRequiredService<StripeGateway>();
    if (provider.Equals("PixManual", StringComparison.OrdinalIgnoreCase))
        return sp.GetRequiredService<PixManualGateway>();

    throw new InvalidOperationException($"Provedor de pagamento não suportado: {provider}");
});

builder.Services.AddScoped<IPaymentCredentialsResolver, PaymentCredentialsResolver>();
builder.Services.AddScoped<IPaymentService, PaymentService>();

// ==================== Repositórios / Serviços ====================
builder.Services.AddScoped<IProdutoRepository, ProdutoRepository>();
builder.Services.AddScoped<ICurrentUser, CurrentUser>();
builder.Services.AddScoped<ICategoriaRepository, CategoriaRepository>();
builder.Services.AddScoped<ICarrinhoRepository, CarrinhoRepository>();
builder.Services.AddScoped<ICarrinhoService, CarrinhoService>();
builder.Services.AddScoped<IClienteRepository, ClienteRepository>();
builder.Services.AddScoped<IPedidoRepository, PedidoRepository>();
builder.Services.AddScoped<IPedidoAppService, PedidoAppService>();
builder.Services.AddScoped<IEmailSenderService, GmailEmailSenderService>();
builder.Services.AddScoped<IUsuarioAppService, UsuarioAppService>();
builder.Services.AddScoped<ILojaConfigService, LojaConfigService>();
builder.Services.AddScoped<IEstoqueService, EstoqueService>();
builder.Services.AddScoped<IEntregaAppService, EntregaAppService>();
builder.Services.AddScoped<INotificationAppService, NotificationAppService>();
builder.Services.Configure<WhatsAppOptions>(builder.Configuration.GetSection("WhatsApp"));
builder.Services.AddHttpClient<IWhatsAppService, WhatsAppService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);
});
builder.Services.AddScoped<ILojaConfigRepository, LojaConfigRepository>();

builder.Services.AddDataProtection();
builder.Services.AddSingleton<IClienteRememberService, ClienteRememberService>();

builder.Services.AddScoped<ICurrentLojaService, CurrentLojaService>();
builder.Services.AddScoped<ITenantResolver, SubdomainTenantResolver>();

builder.Services.AddHostedService<IdentitySeedHostedService>();
builder.Services.AddSignalR();


// Redirecionamento HTTPS no desenvolvimento
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddHttpsRedirection(options =>
    {
        options.HttpsPort = 44321;

        options.RedirectStatusCode =
            StatusCodes.Status307TemporaryRedirect;
    });
}
// Validação periódica das sessões
var app = builder.Build();

// ==================== Provisionamento administrativo ====================
if (administrativeCommand)
{
    try
    {
        if (provisionAdmin)
        {
            Environment.ExitCode =
                await AdminProvisioningCommand.RunAsync(
                    app.Services);
        }
        else if (recoverAdminMfa)
        {
            Environment.ExitCode =
                await AdminMfaRecoveryCommand.RunAsync(
                    app.Services);
        }
    }
    finally
    {
        await app.DisposeAsync();
    }

    return;
}

// ==================== DB Migrations ====================
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<BancoContext>();
    db.Database.Migrate();
}

// ==================== Pipeline ====================
app.UseRequestLocalization(app.Services.GetRequiredService<IOptions<RequestLocalizationOptions>>().Value);

if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
}
else
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

// para localhost também pode usar HTTPS se estiver configurado
//app.UseHttpsRedirection();
app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();

app.UseSession();
app.UseMiddleware<ClienteAutoLoginMiddleware>();

app.UseAuthentication();

// Exige MFA para sessões administrativas.
app.UseMiddleware<AdminMfaMiddleware>();

// Bloqueia entregadores inativos ou sem vínculo válido.
app.UseMiddleware<EntregadorAtivoMiddleware>();

// localhost only: desliga middlewares de subdomínio
if (!LOCALHOST_ONLY)
{
    app.UseMiddleware<RoleSubdomainEnforcerMiddleware>();
    app.UseMiddleware<PortalEntryRedirectMiddleware>();
}

if (!LOCALHOST_ONLY)
{
    app.UseMiddleware<LojaContextMiddleware>();
}

app.UseAuthorization();

// ==================== Endpoints ====================
// ==================== Endpoints ====================
app.MapControllers();

// FORÇA /PainelLojista/Produto/* a usar o controller Produto da RAIZ
app.MapControllerRoute(
    name: "painellojista_produto_root",
    pattern: "PainelLojista/Produto/{action=Index}/{id?}",
    defaults: new { controller = "Produto", area = "" });

// opcional: se também quiser forçar /PainelLojista/Produto sem action
app.MapControllerRoute(
    name: "painellojista_produto_root_index",
    pattern: "PainelLojista/Produto",
    defaults: new { controller = "Produto", action = "Index", area = "" });

app.MapControllerRoute(
    name: "areas",
    pattern: "{area:exists}/{controller=Dashboard}/{action=Index}/{id?}");

app.MapControllerRoute(
    name: "painel_prefix",
    pattern: "PainelLojista/{controller=PainelLojista}/{action=Dashboard}/{id?}");

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.MapHub<WebApplicationPods.Hubs.PedidosHub>("/hubs/pedidos");

app.Run();
