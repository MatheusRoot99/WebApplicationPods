using Microsoft.AspNetCore.Identity;

namespace WebApplicationPods.Services.Interface
{
    public interface IUsuarioAppService
    {
        Task<IdentityResult> CriarAsync(
            string nome,
            string cpf,
            string telefone,
            string? email,
            string senha,
            string? perfil,
            CancellationToken cancellationToken = default);
    }
}