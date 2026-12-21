using System.Drawing.Imaging;
using System.Reflection;
using FocusGuard.Core;
using FocusGuard.Tray;

namespace TrayShots;

/// <summary>TrayShots.exe &lt;folder&gt;: saves a picture of the Phones page with no phones, with a code, and with phones.</summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var folder = Directory.CreateDirectory(args[0]).FullName;
        using var form = new ParentForm("1234");
        form.Show();
        var showPage = typeof(ParentForm).GetMethod("ShowPage", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var phones = (PhonesPage)typeof(ParentForm).GetField("_phones", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
        var status = new StatusInfo { Enabled = true, PinSet = true, AppVersion = "0.7.0" };
        form.ShowStatus(status);
        showPage.Invoke(form, new object[] { "phones" });
        Save("phones-none");
        phones.ShowOffer(new PhoneOffer("https://focusguard.uk/app/#1." + new string('a', 22) + "." + new string('b', 22) + "." + new string('C', 87), DateTimeOffset.Now.AddMinutes(15)));
        Save("phones-code");
        form.ShowStatus(status with { Phones = new() { new("a", "Mum's iPhone", DateTimeOffset.Now, true), new("b", "Dad's Pixel", DateTimeOffset.Now, false) } });
        Save("phones-list");

        void Save(string name)
        {
            Application.DoEvents();
            using var picture = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(picture, new Rectangle(Point.Empty, form.Size));
            picture.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png);
        }
    }
}
