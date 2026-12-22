using System.Drawing;
using System.Windows.Forms;

namespace AMX2;

partial class AboutForm
{
    /// <summary>
    /// Required designer variable.
    /// </summary>
    private System.ComponentModel.IContainer? components = null;

    protected override void Dispose(bool disposing)
    {
        if (disposing && components != null)
        {
            components.Dispose();
        }
        base.Dispose(disposing);
    }

    #region Windows Form Designer generated code

    private void InitializeComponent()
    {
        picLogo = new PictureBox();
        lblTitle = new Label();
        lblVersion = new Label();
        lblCompany = new Label();
        btOk = new Button();
        ((System.ComponentModel.ISupportInitialize)picLogo).BeginInit();
        SuspendLayout();
        // 
        // picLogo
        // 
        picLogo.Location = new Point(24, 20);
        picLogo.Name = "picLogo";
        picLogo.Size = new Size(312, 110);
        picLogo.SizeMode = PictureBoxSizeMode.Zoom;
        picLogo.TabIndex = 0;
        picLogo.TabStop = false;
        // 
        // lblTitle
        // 
        lblTitle.Font = new Font("Segoe UI", 18F, FontStyle.Bold);
        lblTitle.Location = new Point(24, 140);
        lblTitle.Name = "lblTitle";
        lblTitle.Size = new Size(312, 40);
        lblTitle.TabIndex = 1;
        lblTitle.Text = "AMX2";
        lblTitle.TextAlign = ContentAlignment.MiddleCenter;
        // 
        // lblVersion
        // 
        lblVersion.Font = new Font("Segoe UI", 10F);
        lblVersion.Location = new Point(24, 182);
        lblVersion.Name = "lblVersion";
        lblVersion.Size = new Size(312, 24);
        lblVersion.TabIndex = 2;
        lblVersion.Text = "Version";
        lblVersion.TextAlign = ContentAlignment.MiddleCenter;
        // 
        // lblCompany
        // 
        lblCompany.Font = new Font("Segoe UI", 10F);
        lblCompany.Location = new Point(24, 208);
        lblCompany.Name = "lblCompany";
        lblCompany.Size = new Size(312, 24);
        lblCompany.TabIndex = 3;
        lblCompany.Text = "Drax Technology";
        lblCompany.TextAlign = ContentAlignment.MiddleCenter;
        // 
        // btOk
        // 
        btOk.DialogResult = DialogResult.OK;
        btOk.Location = new Point(135, 250);
        btOk.Name = "btOk";
        btOk.Size = new Size(90, 30);
        btOk.TabIndex = 4;
        btOk.Text = "OK";
        btOk.UseVisualStyleBackColor = true;
        // 
        // AboutForm
        // 
        AcceptButton = btOk;
        AutoScaleDimensions = new SizeF(7F, 15F);
        AutoScaleMode = AutoScaleMode.Font;
        CancelButton = btOk;
        ClientSize = new Size(360, 300);
        Controls.Add(picLogo);
        Controls.Add(lblTitle);
        Controls.Add(lblVersion);
        Controls.Add(lblCompany);
        Controls.Add(btOk);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        Name = "AboutForm";
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Text = "About AMX2";
        TopMost = true;
        ((System.ComponentModel.ISupportInitialize)picLogo).EndInit();
        ResumeLayout(false);
    }

    #endregion

    private PictureBox picLogo;
    private Label lblTitle;
    private Label lblVersion;
    private Label lblCompany;
    private Button btOk;
}
