using System;
using System.Collections.Generic;
using MessagePack;

namespace Ink_Canvas.UInk
{
    internal sealed partial class UInkDecoder
    {
        private readonly UInkReadResult result;
        internal UInkDecoder(UInkReadResult result) => this.result = result;
        private static readonly UInkSchema TypeKey = new(1, "type");
        private static readonly UInkSchema ExtensionKeys = new(1, "type name explanation devices workspaces extra");
        private static readonly UInkSchema DeviceKeys = new(2, "guid deviceType name hardware x y width height parentDeviceGuid zIndex extra");
        private static readonly UInkSchema HardwareKeys = new(0, "name id identifiers physicalWidth physicalHeight scaleFactor");
        private static readonly UInkSchema WorkspaceKeys = new(2, "guid workspaceType name parentWorkspaceGuid hostId currentPageIndex extra");
        private static readonly UInkSchema CanvasKeys = new(6, "type pageGuid pageIndex pageNumber layerIndex layerNumber workspaceGuid deviceGuid slideId viewport background pageState pageKind binding extra");
        private static readonly UInkSchema BackgroundKeys = new(1, "color pattern");
        private static readonly UInkSchema ViewportKeys = new(3, "x y scale");
        private UInkFields Fields(UInkValue raw, UInkSchema keys) => new(raw, keys, result);
        private Dictionary<string, string> Extra(UInkFields f) => UInkFields.Strings(f["extra"], true, result);

        internal static int Type(UInkValue raw)
        {
            var r = raw.Reader();
            if (r.NextMessagePackType == MessagePackType.Array) return 0;
            if (r.NextMessagePackType != MessagePackType.Map) return -1;
            int n = r.ReadMapHeader();
            for (int i = 0; i < n; i++)
            {
                if (TypeKey.Key(ref r) == 0) return (int)UInkNumeric.Unsigned(ref r, ushort.MaxValue);
                r.Skip();
            }
            return -1;
        }

        internal UInkHeader Header(UInkValue raw)
        {
            var r = raw.Reader();
            if (r.NextMessagePackType != MessagePackType.Array || r.ReadArrayHeader() != 7 ||
                UInkNumeric.Unsigned(ref r, ushort.MaxValue) != 0) throw new UInkFieldException();
            ushort version = (ushort)UInkNumeric.Unsigned(ref r, ushort.MaxValue);
            result.Version = version;
            if (version < 10 || version > 19) throw new UInkFieldException(); // HDR-2、VER-3
            return new UInkHeader
            {
                Version = version, Guid = UInkValue.Take(ref r).GuidText(),
                DeviceNum = (uint)UInkNumeric.Unsigned(ref r, uint.MaxValue),
                WorkspaceNum = (uint)UInkNumeric.Unsigned(ref r, uint.MaxValue),
                PageNum = (uint)UInkNumeric.Unsigned(ref r, uint.MaxValue), Time = UInkNumeric.Unsigned(ref r)
            };
        }

        internal UInkHeaderExtension Extension(UInkValue raw)
        {
            var f = Fields(raw, ExtensionKeys);
            return new UInkHeaderExtension
            {
                Name = f.Text("name"), Explanation = f.Text("explanation"), Extra = Extra(f),
                Devices = Registry(f["devices"], Device, d => d.Guid, d => d.ParentDeviceGuid, d => d.ParentDeviceGuid = null, out bool devicesDeclared),
                Workspaces = Registry(f["workspaces"], Workspace, w => w.Guid, w => w.ParentWorkspaceGuid, w => w.ParentWorkspaceGuid = null, out bool workspacesDeclared),
                DevicesDeclared = devicesDeclared, WorkspacesDeclared = workspacesDeclared
            };
        }

        private List<T> Registry<T>(UInkValue raw, Func<UInkValue, T> decode, Func<T, string> id,
            Func<T, string> parent, Action<T> detach, out bool declared) where T : class
        {
            declared = false;
            if (!raw.Present) return null;
            var r = raw.Reader();
            if (r.NextMessagePackType != MessagePackType.Array) throw new UInkFieldException();
            int count = r.ReadArrayHeader();
            // HEXT-3/5：空数组是隐式单例，非空数组即使修复后全空也保留显式身份。
            declared = count > 0;
            if (count > 1024) throw new UInkBudgetException();
            var list = new List<T>(count);
            var byId = new Dictionary<string, T>(count);
            for (int i = 0; i < count; i++)
            {
                var value = UInkValue.Take(ref r);
                try
                {
                    T item = decode(value);
                    if (byId.TryAdd(id(item), item)) list.Add(item);
                    else result.Note("HEXT-2");
                }
                catch (UInkFieldException ex) when (ex is not UInkDuplicateKey) { result.Note("HEXT-13"); }
            }
            // DEV-7、HEXT-13：每条父引用最多遍历一次，保留注册顺序。
            var visited = new HashSet<T>();
            var chain = new HashSet<T>();
            foreach (T start in list)
            {
                chain.Clear();
                T item = start;
                while (visited.Add(item))
                {
                    chain.Add(item);
                    string p = parent(item);
                    if (p == null) break;
                    if (!byId.TryGetValue(p, out var next) || chain.Contains(next))
                    {
                        detach(item);
                        result.Note("FILE-22");
                        break;
                    }
                    item = next;
                }
            }
            return list;
        }

        private UInkDevice Device(UInkValue raw)
        {
            var f = Fields(raw, DeviceKeys);
            var d = new UInkDevice { Guid = f["guid"].GuidText(), DeviceType = f["deviceType"].Int(), Name = f.Text("name"), Extra = Extra(f) };
            if (f["hardware"].Present) d.Hardware = Recover(f["hardware"], Hardware, "DEV-4");
            // 先收齐字段再解释坐标；Window 与 Display 的同名键有不同数值类型。
            if (d.DeviceType == 0)
            {
                d.DisplayX = f["x"].Int(); d.DisplayY = f["y"].Int();
                d.DisplayWidth = f["width"].UInt(); d.DisplayHeight = f["height"].UInt();
                if (d.DisplayWidth == 0 || d.DisplayHeight == 0) throw new UInkFieldException();
            }
            else if (d.DeviceType == 1)
            {
                d.WindowX = f["x"].Float(); d.WindowY = f["y"].Float();
                d.WindowWidth = f["width"].Positive(); d.WindowHeight = f["height"].Positive();
                d.ZIndex = f["zIndex"].UInt();
                if (f["parentDeviceGuid"].Present) d.ParentDeviceGuid = f["parentDeviceGuid"].GuidText();
                else result.Note("DEV-7");
            }
            else { d.DeviceType = 0; result.Note("FILE-21"); }
            return d;
        }

        private UInkHardware Hardware(UInkValue raw)
        {
            var f = Fields(raw, HardwareKeys);
            var h = new UInkHardware { Name = f.Text("name"), Id = f.Text("id"),
                Identifiers = UInkFields.Strings(f["identifiers"], false, result),
                PhysicalWidth = f.UInt("physicalWidth"), PhysicalHeight = f.UInt("physicalHeight"),
                ScaleFactor = f.Float("scaleFactor") };
            if (h.PhysicalWidth == 0 || h.PhysicalHeight == 0 || h.ScaleFactor <= 0) throw new UInkFieldException();
            return h;
        }

        private UInkWorkspace Workspace(UInkValue raw)
        {
            var f = Fields(raw, WorkspaceKeys);
            var w = new UInkWorkspace { Guid = f["guid"].GuidText(), WorkspaceType = f["workspaceType"].Int(),
                Name = f.Text("name"), HostId = f.Text("hostId"), CurrentPageIndex = f.UInt("currentPageIndex"), Extra = Extra(f) };
            if (f["parentWorkspaceGuid"].Present) w.ParentWorkspaceGuid = f["parentWorkspaceGuid"].GuidText();
            if (w.WorkspaceType < 0 || w.WorkspaceType > 2)
            {
                w.WorkspaceType = 1; w.HostId = null; result.Note("HEXT-14");
            }
            return w;
        }

        private T Recover<T>(UInkValue value, Func<UInkValue, T> decode, string rule) where T : class
        {
            if (!value.Present) return null;
            try { return decode(value); }
            catch (UInkFieldException ex) when (ex is not UInkDuplicateKey) { result.Note(rule); return null; }
        }

        internal UInkCanvas Canvas(UInkValue raw)
        {
            var f = Fields(raw, CanvasKeys);
            var c = new UInkCanvas { PageGuid = f["pageGuid"].GuidText(), PageIndex = f["pageIndex"].UInt(),
                PageNumber = f["pageNumber"].UInt(), LayerIndex = f["layerIndex"].UInt(), LayerNumber = f["layerNumber"].UInt(),
                SlideId = f.Int("slideId"), Extra = Extra(f) };
            if (f["workspaceGuid"].Present) c.WorkspaceGuid = f["workspaceGuid"].GuidText();
            if (f["deviceGuid"].Present) c.DeviceGuid = f["deviceGuid"].GuidText();
            if (c.LayerIndex != 0)
            {
                if (f["viewport"].Present || f["background"].Present || f["pageState"].Present || f["pageKind"].Present || f["binding"].Present)
                    result.Note("CANVAS-8");
                return c;
            }
            c.PageState = f["pageState"].Enum(result, 1, "CANVAS-12");
            c.PageKind = f["pageKind"].Enum(result, 1, "CANVAS-12");
            c.Binding = f["binding"].Enum(result, 1, "CANVAS-12");
            c.Viewport = Recover(f["viewport"], Viewport, "CANVAS-22");
            c.Background = Recover(f["background"], Background, "CANVAS-10");
            return c;
        }

        private UInkViewport Viewport(UInkValue raw)
        {
            var f = Fields(raw, ViewportKeys);
            return new UInkViewport { X = f["x"].Float(), Y = f["y"].Float(), Scale = f["scale"].Positive() };
        }

        private UInkBackground Background(UInkValue raw)
        {
            var f = Fields(raw, BackgroundKeys);
            return new UInkBackground { Color = Color(f["color"]), Pattern = f["pattern"].Enum(result, 2, "CANVAS-9") };
        }
    }
}
