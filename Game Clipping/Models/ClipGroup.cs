using System.Collections.Generic;
using System.Linq;

namespace Game_Clipping.Models
{
    // One game's section in the Library grid: its name, a summary line, and its clips.
    // A folded-up section keeps its heading but holds no clips.
    public sealed class ClipGroup : List<ClipItem>
    {
        public string Game { get; }
        public string Summary { get; }
        public bool IsCollapsed { get; }
        public string Chevron => IsCollapsed ? "\uE76C" : "\uE70D";   // right arrow / down arrow

        public ClipGroup(string game, IEnumerable<ClipItem> clips, bool collapsed)
        {
            Game = game;
            IsCollapsed = collapsed;
            var list = clips.ToList();
            long bytes = list.Sum(c => c.SizeBytes);
            string size = bytes >= 1L << 30 ? $"{bytes / 1073741824.0:0.0} GB" : $"{bytes / 1048576.0:0} MB";
            Summary = $"{list.Count} {(list.Count == 1 ? "clip" : "clips")} · {size}";
            if (!collapsed) AddRange(list);
        }
    }
}
