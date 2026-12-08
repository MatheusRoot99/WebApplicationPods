using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WebApplicationPods.Infra
{
    public sealed class IdentitySeedHostedService : IHostedService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<IdentitySeedHostedService> _logger;

        private static readonly string[] Roles =
        {
            "Admin", "Lojista", "Cliente", "Entregador"
        };

        public IdentitySeedHostedService(IServiceScopeFactory scopeFactory,
            ILogger<IdentitySeedHostedService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            using var scope = _scopeFactory.CreateScope();
            var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<int>>>();

            foreach (var role in Roles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await roleManager.RoleExistsAsync(role))
                    continue;

                var result = await roleManager.CreateAsync(new IdentityRole<int>(role));
                if (!result.Succeeded)
                {
                    var errors = string.Join(", ", result.Errors.Select(error => error.Code));
                    _logger.LogError("Falha ao criar o perfil {RoleName}. Erros: {Errors}", role, errors);
                    throw new InvalidOperationException($"Não foi possível criar o perfil {role}.");
                }

                _logger.LogInformation("Perfil {RoleName} criado com sucesso.", role);
            }

            // O Program.cs já aplica as migrações antes de iniciar os hosted services.
            // Nenhuma conta administrativa é criada automaticamente.
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}