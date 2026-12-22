using System;
using System.Drawing;
using System.Windows.Forms;

namespace AMX2;

// Help > About.  Laid out in the Designer; the logo is picLogo's Image, set there too.
public partial class AboutForm : Form
{
    public AboutForm()
    {
        InitializeComponent();
        lblVersion.Text = "Version " + Application.ProductVersion.Split('+')[0];
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // Until a logo is chosen in the Designer, show the program's own icon.
        if (picLogo.Image == null && Owner?.Icon is { } icon)
        {
            picLogo.SizeMode = PictureBoxSizeMode.CenterImage;
            picLogo.Image = icon.ToBitmap();
        }
    }
}
