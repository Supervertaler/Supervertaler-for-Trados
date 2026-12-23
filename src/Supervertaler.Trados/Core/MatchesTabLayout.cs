using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// The Matches tab's three boxes (217): their order from top to bottom and each box's share of the height.
    /// One list, as agreed: a box's share belongs to the box, so it follows the box when the order changes.
    /// Shares are proportions (they add up to 1), never pixels, so one saved layout fits 125% and 250% alike.
    ///
    /// <para>Saved as one string, e.g. <c>termlens:0.4,evertm:0.45,comments:0.15</c>. Anything that is not exactly
    /// the three known boxes with usable numbers is read as the default layout: a damaged setting can never leave
    /// a box missing or zero pixels tall.</para>
    ///
    /// <para>No WinForms here, so the rules are tested without a window (tools\matches_tab_test.ps1).</para>
    /// </summary>
    internal sealed class MatchesTabLayout
    {
        public const string TermLens = "termlens";
        public const string EverTm = "evertm";
        public const string Comments = "comments";

        /// <summary>No box is ever remembered smaller than this share of the height.</summary>
        public const double MinShare = 0.05;

        static readonly string[] DefaultOrder = { TermLens, EverTm, Comments };
        static readonly double[] DefaultShares = { 0.40, 0.45, 0.15 };

        readonly List<string> _order = new List<string>();
        readonly Dictionary<string, double> _share = new Dictionary<string, double>();

        MatchesTabLayout() { }

        /// <summary>The boxes, top to bottom.</summary>
        public IReadOnlyList<string> Order => _order;

        /// <summary>A box's place from the top (-1 for an unknown box).</summary>
        public int IndexOf(string box) => _order.IndexOf(box);

        /// <summary>A box's share of the height (0 for an unknown box).</summary>
        public double Share(string box) => _share.TryGetValue(box ?? "", out var s) ? s : 0;

        public static MatchesTabLayout Default()
        {
            var l = new MatchesTabLayout();
            for (int i = 0; i < DefaultOrder.Length; i++)
            {
                l._order.Add(DefaultOrder[i]);
                l._share[DefaultOrder[i]] = DefaultShares[i];
            }
            return l;
        }

        /// <summary>
        /// Reads a saved layout. Empty, or damaged in any way: the default layout, with <paramref name="damaged"/>
        /// set when there was something saved that could not be used.
        /// </summary>
        public static MatchesTabLayout Parse(string saved, out bool damaged)
        {
            damaged = false;
            if (string.IsNullOrWhiteSpace(saved)) return Default();
            try
            {
                var l = new MatchesTabLayout();
                foreach (var part in saved.Split(','))
                {
                    var pair = part.Split(':');
                    if (pair.Length != 2) { damaged = true; return Default(); }
                    string box = pair[0].Trim().ToLowerInvariant();
                    if (Array.IndexOf(DefaultOrder, box) < 0 || l._share.ContainsKey(box)
                        || !double.TryParse(pair[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var share)
                        || double.IsNaN(share) || double.IsInfinity(share) || share <= 0)
                    { damaged = true; return Default(); }
                    l._order.Add(box);
                    l._share[box] = share;
                }
                if (l._order.Count != DefaultOrder.Length) { damaged = true; return Default(); }
                l.Normalise();
                return l;
            }
            catch
            {
                damaged = true;
                return Default();
            }
        }

        public string Serialize() =>
            string.Join(",", _order.Select(b => b + ":" + _share[b].ToString("0.####", CultureInfo.InvariantCulture)));

        /// <summary>Whether a box can move up (<paramref name="delta"/> -1) or down (+1).</summary>
        public bool CanMove(string box, int delta)
        {
            int i = _order.IndexOf(box);
            return i >= 0 && (delta == -1 || delta == 1) && i + delta >= 0 && i + delta < _order.Count;
        }

        /// <summary>Swaps a box with its neighbour above (-1) or below (+1). Shares stay with their boxes.</summary>
        public bool Move(string box, int delta)
        {
            if (!CanMove(box, delta)) return false;
            int i = _order.IndexOf(box);
            _order[i] = _order[i + delta];
            _order[i + delta] = box;
            return true;
        }

        /// <summary>
        /// A divider was dragged: the two boxes beside it keep their joint share, of which
        /// <paramref name="upperFraction"/> (0 to 1) now goes to the upper one. Neither drops below
        /// <see cref="MinShare"/> (when their joint share allows it).
        /// </summary>
        public void Resize(string upper, string lower, double upperFraction)
        {
            if (!_share.ContainsKey(upper ?? "") || !_share.ContainsKey(lower ?? "") || upper == lower) return;
            if (double.IsNaN(upperFraction) || double.IsInfinity(upperFraction)) return;
            double joint = _share[upper] + _share[lower];
            double min = Math.Min(MinShare, joint / 2);
            double up = Math.Max(min, Math.Min(joint - min, joint * upperFraction));
            _share[upper] = up;
            _share[lower] = joint - up;
        }

        /// <summary>Shares add up to 1 and none is below <see cref="MinShare"/>.</summary>
        void Normalise()
        {
            double sum = _share.Values.Sum();
            foreach (var b in _order.ToList()) _share[b] = _share[b] / sum;
            // Raise the small ones to the minimum, and take that from the others in proportion to what each has
            // above the minimum, so none of them is pushed below it. (Three boxes at 5% leave 85% to take from.)
            var small = _order.Where(b => _share[b] < MinShare).ToList();
            if (small.Count == 0) return;
            double needed = small.Sum(b => MinShare - _share[b]);
            double spare = _order.Where(b => !small.Contains(b)).Sum(b => _share[b] - MinShare);
            foreach (var b in _order.ToList())
                _share[b] = small.Contains(b) ? MinShare : _share[b] - needed * (_share[b] - MinShare) / spare;
        }
    }
}
