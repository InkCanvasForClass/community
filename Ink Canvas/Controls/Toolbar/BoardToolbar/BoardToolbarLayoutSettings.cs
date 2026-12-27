using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using Newtonsoft.Json;
using System.Collections.Generic;
using System.Linq;

namespace Ink_Canvas.Controls.Toolbar.BoardToolbar
{
    public class BoardToolbarComponentEntry
    {
        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("position")]
        public string Position { get; set; } = "Middle";

        [JsonProperty("showSeparateBorder")]
        public bool ShowSeparateBorder { get; set; } = false;

        [JsonProperty("settings")]
        public Dictionary<string, object> Settings { get; set; } = new Dictionary<string, object>();

        [JsonProperty("hidingRuleset")]
        public ToolbarRuleset HidingRuleset { get; set; }

        public double? GetSettingDouble(string key)
        {
            if (Settings != null && Settings.TryGetValue(key, out var val))
            {
                if (val is double d) return d;
                if (val is long l) return l;
                if (val is int i) return i;
                if (val != null && double.TryParse(val.ToString(), out var parsed)) return parsed;
            }
            return null;
        }

        public string GetSettingString(string key)
        {
            if (Settings != null && Settings.TryGetValue(key, out var val))
                return val?.ToString();
            return null;
        }

        public bool GetSettingBool(string key)
        {
            if (Settings != null && Settings.TryGetValue(key, out var val))
            {
                if (val is bool b) return b;
                if (val != null && bool.TryParse(val.ToString(), out var parsed)) return parsed;
            }
            return false;
        }

        public void SetSetting(string key, object value)
        {
            if (Settings == null) Settings = new Dictionary<string, object>();
            Settings[key] = value;
        }
    }

    public class BoardToolbarGroupEntry
    {
        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("components")]
        public List<BoardToolbarComponentEntry> Components { get; set; } = new List<BoardToolbarComponentEntry>();

        [JsonProperty("settings")]
        public Dictionary<string, object> Settings { get; set; } = new Dictionary<string, object>();
    }

    public class BoardToolbarAreaEntry
    {
        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("groups")]
        public List<BoardToolbarGroupEntry> Groups { get; set; } = new List<BoardToolbarGroupEntry>();
    }

    public class BoardToolbarLayoutSettings
    {
        [JsonProperty("areas")]
        public List<BoardToolbarAreaEntry> Areas { get; set; } = new List<BoardToolbarAreaEntry>();

        public static BoardToolbarLayoutSettings CreateDefault()
        {
            return new BoardToolbarLayoutSettings
            {
                Areas = new List<BoardToolbarAreaEntry>
                {
                    new BoardToolbarAreaEntry
                    {
                        Id = "left",
                        Groups = new List<BoardToolbarGroupEntry>
                        {
                            new BoardToolbarGroupEntry
                            {
                                Id = "page",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new BoardToolbarComponentEntry { Id = "board.previousPage" },
                                    new BoardToolbarComponentEntry { Id = "board.pageInfo" },
                                    new BoardToolbarComponentEntry { Id = "board.nextPage" }
                                }
                            },
                            new BoardToolbarGroupEntry
                            {
                                Id = "videoBooth",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new BoardToolbarComponentEntry { Id = "board.videoBooth" }
                                }
                            }
                        }
                    },
                    new BoardToolbarAreaEntry
                    {
                        Id = "center",
                        Groups = new List<BoardToolbarGroupEntry>
                        {
                            new BoardToolbarGroupEntry
                            {
                                Id = "view",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new BoardToolbarComponentEntry { Id = "board.gesture" },
                                    new BoardToolbarComponentEntry { Id = "board.backgroundColor" }
                                }
                            },
                            new BoardToolbarGroupEntry
                            {
                                Id = "tools",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new BoardToolbarComponentEntry { Id = "board.select" },
                                    new BoardToolbarComponentEntry { Id = "board.pen" },
                                    new BoardToolbarComponentEntry { Id = "board.inkFreeze" },
                                    new BoardToolbarComponentEntry { Id = "board.roaming" },
                                    new BoardToolbarComponentEntry { Id = "board.eraser" },
                                    new BoardToolbarComponentEntry { Id = "board.shape" },
                                    new BoardToolbarComponentEntry { Id = "board.insertImage" },
                                    new BoardToolbarComponentEntry { Id = "board.undo" },
                                    new BoardToolbarComponentEntry { Id = "board.redo" }
                                }
                            },
                            new BoardToolbarGroupEntry
                            {
                                Id = "system",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new BoardToolbarComponentEntry { Id = "board.tools" },
                                    new BoardToolbarComponentEntry { Id = "board.exit" }
                                }
                            }
                        }
                    },
                    new BoardToolbarAreaEntry
                    {
                        Id = "right",
                        Groups = new List<BoardToolbarGroupEntry>
                        {
                            new BoardToolbarGroupEntry
                            {
                                Id = "page",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new BoardToolbarComponentEntry { Id = "board.addNewPage" },
                                    new BoardToolbarComponentEntry { Id = "board.previousPage" },
                                    new BoardToolbarComponentEntry { Id = "board.pageInfo" },
                                    new BoardToolbarComponentEntry { Id = "board.nextPage" }
                                }
                            }
                        }
                    }
                }
            };
        }

        /// <summary>
        /// 视频展台专用默认布局：左侧保留页码组与独立的「回到白板」组，
        /// 中间为书写工具、展台操作以及与白板对应位置的「工具 + 退出」，右侧为相册展开与翻页。
        /// </summary>
        public static BoardToolbarLayoutSettings CreateDefaultVideoBooth()
        {
            return new BoardToolbarLayoutSettings
            {
                Areas = new List<BoardToolbarAreaEntry>
                {
                    new BoardToolbarAreaEntry
                    {
                        Id = "left",
                        Groups = new List<BoardToolbarGroupEntry>
                        {
                            new BoardToolbarGroupEntry
                            {
                                Id = "page",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new BoardToolbarComponentEntry { Id = "board.previousPage" },
                                    new BoardToolbarComponentEntry { Id = "board.pageInfo" },
                                    new BoardToolbarComponentEntry { Id = "board.nextPage" }
                                }
                            },
                            new BoardToolbarGroupEntry
                            {
                                Id = "videoBooth",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new BoardToolbarComponentEntry { Id = "board.videoBooth" }
                                }
                            }
                        }
                    },
                    new BoardToolbarAreaEntry
                    {
                        Id = "center",
                        Groups = new List<BoardToolbarGroupEntry>
                        {
                            new BoardToolbarGroupEntry
                            {
                                Id = "tools",
                                Components = BoardToolbarRegistry.VideoBoothAnnotationToolIds
                                    .Select(id => new BoardToolbarComponentEntry { Id = id })
                                    .ToList()
                            },
                            new BoardToolbarGroupEntry
                            {
                                Id = "videoBooth",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new BoardToolbarComponentEntry { Id = BoardToolbarRegistry.BoothCaptureItemId },
                                    new BoardToolbarComponentEntry { Id = BoardToolbarRegistry.BoothRotateItemId },
                                    new BoardToolbarComponentEntry { Id = BoardToolbarRegistry.BoothCorrectionItemId },
                                    new BoardToolbarComponentEntry { Id = BoardToolbarRegistry.BoothScanItemId },
                                    new BoardToolbarComponentEntry { Id = BoardToolbarRegistry.BoothImportItemId },
                                    new BoardToolbarComponentEntry { Id = BoardToolbarRegistry.BoothExportItemId },
                                    new BoardToolbarComponentEntry { Id = BoardToolbarRegistry.BoothMenuItemId }
                                }
                            },
                            new BoardToolbarGroupEntry
                            {
                                Id = "system",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new BoardToolbarComponentEntry { Id = "board.tools" },
                                    new BoardToolbarComponentEntry { Id = "board.exit" }
                                }
                            }
                        }
                    },
                    new BoardToolbarAreaEntry
                    {
                        Id = "right",
                        Groups = new List<BoardToolbarGroupEntry>
                        {
                            new BoardToolbarGroupEntry
                            {
                                Id = "page",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new BoardToolbarComponentEntry { Id = BoardToolbarRegistry.BoothExpandItemId },
                                    new BoardToolbarComponentEntry { Id = "board.previousPage" },
                                    new BoardToolbarComponentEntry { Id = "board.pageInfo" },
                                    new BoardToolbarComponentEntry { Id = "board.nextPage" }
                                }
                            }
                        }
                    }
                }
            };
        }
    }
}
