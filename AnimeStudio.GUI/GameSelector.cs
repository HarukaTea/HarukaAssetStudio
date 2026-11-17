using System;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    partial class GameSelector : Form
    {
        private readonly MainForm _parent;

        public GameSelector(MainForm parent)
        {
            InitializeComponent();
            _parent = parent;
            versionCombo.DisplayMember = nameof(Game.DisplayName);
            versionCombo.FormattingEnabled = true;
            versionCombo.Format += (_, e) =>
            {
                if (e.ListItem is Game game) e.Value = UiText.GameVersion(game.Type);
            };
            versionCombo.DataSource = GameManager.GetGames();
            versionCombo.SelectedItem = Studio.Game ?? GameManager.GetGame(GameType.GI);
        }

        private void confirmBtn_Click(object sender, EventArgs e)
        {
            if (versionCombo.SelectedItem is Game game)
            {
                _parent.updateGame(game);
                DialogResult = DialogResult.OK;
                Close();
            }
        }
    }
}
