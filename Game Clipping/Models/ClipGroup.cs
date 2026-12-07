using System.Collections.Generic;
using System.Linq;

namespace Game_Clipping.Models
{
    // One game's section in the Library grid: its name, a summary line, and its clips
    public sealed class ClipGroup : List<ClipItem>
    {
        public string Game { get; }
        public string Summary { get; }

        public ClipGroup(string game, IEnumerable<ClipItem> clips) : base(clips)
        {
            Game = game;
            long bytes = this.Sum(c => c.SizeBytes);
            string size = bytes >= 1L << 30 ? $"{bytes / 1073741824.0:0.0} GB" : $"{bytes / 1048576.0:0} MB";
            Summary = $"{Count} {(Count == 1 ? "clip" : "clips")} · {size}";
        }
    }
}
