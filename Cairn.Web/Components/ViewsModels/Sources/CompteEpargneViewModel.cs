using Cairn.Application.DTO.FluxBancaires;
using Cairn.Web.GestionSession;

namespace Cairn.Web.Components.ViewsModels.Sources
{
    public class CompteEpargneViewModel(SessionService sessionService)
    {
        private readonly SessionService _sessionService = sessionService;

        public SourceDto Source { get; set; } = null!;

        // USER CONNECTE
        public int IdUser { get; set; }
        public string PrenomUser { get; set; } = string.Empty;

        //MAJ VUE
        public event Action OnChange = null!;
        public void NotifyStateChanged() => OnChange?.Invoke();

        public bool ActionEnCours { get; set; } = false;

        public async Task StartLoadData(SourceDto sourceSelectionnee)
        {
            ActionEnCours = true;

            try
            {
                await InitialiserSession();

                Source = sourceSelectionnee;
            }
            finally
            {
                ActionEnCours = false;
            }
        }

        private async Task InitialiserSession()
        {
            await _sessionService.VerifierInitialisation();
            IdUser = _sessionService.Id;
        }
    }
}
