using Microsoft.AspNetCore.Identity;
using WebApplicationPods.Models;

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

        Task<IdentityResult> CriarEntregadorAsync(
            int lojaId,
            EntregadorCreateViewModel vm,
            CancellationToken cancellationToken = default);
    }
}