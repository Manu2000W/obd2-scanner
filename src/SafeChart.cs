using System.Drawing;
using System.Windows.Forms;
using System.Windows.Forms.DataVisualization.Charting;

namespace OBD2Scanner
{
    /// <summary>
    /// De standaard Chart gooit een fout ("Width must be greater than 0px") als het tekengebied
    /// te klein wordt (klein venster, splitter ver weggeschoven, meerdere grafieken onder elkaar).
    /// Deze variant slaat het tekenen dan gewoon over.
    /// </summary>
    public sealed class SafeChart : Chart
    {
        protected override void OnResize(System.EventArgs e)
        {
            // Tijdens het opbouwen van het venster kan het grafiekvlak 0 px breed/hoog zijn.
            if (Width <= 0 || Height <= 0) return;
            try { base.OnResize(e); } catch (System.ArgumentException) { }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            int minHeight = 40 * System.Math.Max(1, ChartAreas.Count);
            if (Width < 80 || Height < minHeight)
            {
                e.Graphics.Clear(BackColor);
                return;
            }
            try
            {
                base.OnPaint(e);
            }
            catch
            {
                e.Graphics.Clear(BackColor);
                using (var f = new Font("Segoe UI", 9F))
                    e.Graphics.DrawString("Grafiekvlak te klein – maak het venster of het grafiekdeel groter.", f, Brushes.Gray, 8, 8);
            }
        }
    }
}
