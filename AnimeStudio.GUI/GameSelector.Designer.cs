namespace AnimeStudio.GUI
{
    partial class GameSelector
    {
        private System.ComponentModel.IContainer components = null;
        private System.Windows.Forms.ComboBox versionCombo;

        protected override void Dispose(bool disposing)
        {
            if (disposing) components?.Dispose();
            base.Dispose(disposing);
        }

        private void InitializeComponent()
        {
            var layout = new System.Windows.Forms.TableLayoutPanel();
            var label = new System.Windows.Forms.Label();
            versionCombo = new System.Windows.Forms.ComboBox();
            var buttons = new System.Windows.Forms.FlowLayoutPanel();
            var confirmBtn = new System.Windows.Forms.Button();
            var cancelBtn = new System.Windows.Forms.Button();
            SuspendLayout();
            layout.Dock = System.Windows.Forms.DockStyle.Fill;
            layout.Padding = new System.Windows.Forms.Padding(16);
            layout.ColumnCount = 1;
            layout.RowCount = 3;
            layout.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.AutoSize));
            layout.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Percent, 100));
            layout.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.AutoSize));
            label.Text = "选择与原神资源文件匹配的版本：";
            label.AutoSize = true;
            label.Margin = new System.Windows.Forms.Padding(3, 3, 3, 12);
            versionCombo.Dock = System.Windows.Forms.DockStyle.Top;
            versionCombo.DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList;
            buttons.Dock = System.Windows.Forms.DockStyle.Fill;
            buttons.AutoSize = true;
            buttons.FlowDirection = System.Windows.Forms.FlowDirection.RightToLeft;
            confirmBtn.Text = "确定";
            confirmBtn.AutoSize = true;
            confirmBtn.Click += confirmBtn_Click;
            cancelBtn.Text = "取消";
            cancelBtn.AutoSize = true;
            cancelBtn.DialogResult = System.Windows.Forms.DialogResult.Cancel;
            buttons.Controls.Add(cancelBtn);
            buttons.Controls.Add(confirmBtn);
            layout.Controls.Add(label, 0, 0);
            layout.Controls.Add(versionCombo, 0, 1);
            layout.Controls.Add(buttons, 0, 2);
            Controls.Add(layout);
            AcceptButton = confirmBtn;
            CancelButton = cancelBtn;
            AutoScaleDimensions = new System.Drawing.SizeF(7F, 15F);
            AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            ClientSize = new System.Drawing.Size(430, 160);
            FormBorderStyle = System.Windows.Forms.FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = System.Windows.Forms.FormStartPosition.CenterParent;
            Text = "原神资源版本";
            ResumeLayout(false);
        }
    }
}
