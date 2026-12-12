using System.ComponentModel.DataAnnotations;

namespace WebApplicationPods.Models
{
    public class EntregadorEditViewModel
    {
        public int Id { get; set; }

        public int? UserId { get; set; }

        [Required(ErrorMessage = "Informe o nome.")]
        [StringLength(150)]
        [Display(Name = "Nome")]
        public string Nome { get; set; } = string.Empty;

        [Required(ErrorMessage = "Informe o CPF.")]
        [StringLength(11, MinimumLength = 11)]
        [Display(Name = "CPF (apenas dígitos)")]
        public string CPF { get; set; } = string.Empty;

        [Required(ErrorMessage = "Informe o telefone.")]
        [StringLength(25)]
        [Display(Name = "Telefone (com DDD)")]
        public string PhoneNumber { get; set; } = string.Empty;

        [EmailAddress(ErrorMessage = "Informe um e-mail válido.")]
        [StringLength(254)]
        [Display(Name = "E-mail")]
        public string? Email { get; set; }

        [Display(Name = "Veículo")]
        [StringLength(80)]
        public string? Veiculo { get; set; }

        [Display(Name = "Placa")]
        [StringLength(20)]
        public string? PlacaVeiculo { get; set; }

        [Display(Name = "Observações")]
        [StringLength(500)]
        public string? Observacoes { get; set; }

        [Display(Name = "Ativo")]
        public bool Ativo { get; set; }
    }
}