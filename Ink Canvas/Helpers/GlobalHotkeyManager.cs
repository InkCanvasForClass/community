using Newtonsoft.Json;
using NHotkey.Wpf;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Input;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 全局快捷键管理器 - 使用NHotkey库实现全局快捷键功能
    /// </summary>
    public class GlobalHotkeyManager : IDisposable
    {
        #region Private Fields
        private readonly Dictionary<string, HotkeyInfo> _registeredHotkeys;
        private readonly Dictionary<string, HotkeyConfigItem> _configuredHotkeys;
        // 插件请求的快捷键定义。与“当前已注册到系统”分离，便于总开关/插件选项切换后恢复。
        private readonly Dictionary<string, HotkeyInfo> _pluginHotkeyRequests;
        // 当前实际已注册的插件热键名：不参与上下文门控，普通上下文刷新也不会注销它们。
        private readonly HashSet<string> _pluginHotkeyIds = new HashSet<string>(StringComparer.Ordinal);
        private readonly MainWindow _mainWindow;
        private bool _isDisposed;
        private bool _hotkeysShouldBeRegistered;
        private bool _isContextHotkeyDisabled;
        private bool _allowContextExemptRegistration;

        private static readonly HashSet<string> DrawingHotkeyNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "DrawTool", "EraserTool", "BlackboardTool", "QuitDrawTool",
            "Pen1", "Pen2", "Pen3", "Pen4", "Pen5", "DrawLine"
        };

        // 多屏幕支持相关字段
        private Screen _currentScreen;
        private bool _isMultiScreenMode = false;
        private bool _enableScreenSpecificHotkeys = true; // 是否启用基于屏幕的热键注册

        // 智能热键管理相关字段
        private bool _isWindowFocused = false;
        private bool _isMouseOverWindow = false;
        private System.Windows.Threading.DispatcherTimer _mousePositionTimer;

        // 配置文件路径
        private static readonly string HotkeyConfigFile = Path.Combine(App.RootPath, "Configs", "HotkeyConfig.json");
        #endregion

        #region Constructor
        public GlobalHotkeyManager(MainWindow mainWindow)
        {
            _mainWindow = mainWindow ?? throw new ArgumentNullException(nameof(mainWindow));
            _registeredHotkeys = new Dictionary<string, HotkeyInfo>();
            _configuredHotkeys = new Dictionary<string, HotkeyConfigItem>(StringComparer.Ordinal);
            _pluginHotkeyRequests = new Dictionary<string, HotkeyInfo>(StringComparer.Ordinal);
            _hotkeysShouldBeRegistered = IsGlobalHotkeysEnabled();

            // 初始化多屏幕支持
            InitializeMultiScreenSupport();

            // 启动时确保配置文件存在
            EnsureConfigFileExists();
            LoadConfiguredHotkeysFromFile();
        }
        #endregion

        #region Public Methods
        /// <summary>当前实际已注册到系统的内置快捷键数量。</summary>
        public int RegisteredHotkeyCount
        {
            get
            {
                var count = 0;
                foreach (var hotkeyName in _registeredHotkeys.Keys)
                {
                    if (!_pluginHotkeyIds.Contains(hotkeyName))
                        count++;
                }

                return count;
            }
        }

        /// <summary>当前实际已注册到系统的插件快捷键数量。</summary>
        public int RegisteredPluginHotkeyCount
        {
            get
            {
                var count = 0;
                foreach (var hotkeyName in _pluginHotkeyIds)
                {
                    if (_registeredHotkeys.ContainsKey(hotkeyName))
                        count++;
                }

                return count;
            }
        }

        /// <summary>全局快捷键当前是否处于可注册状态。</summary>
        public bool IsGlobalHotkeyRegistrationEnabled =>
            IsGlobalHotkeysEnabled() && _hotkeysShouldBeRegistered && !_isContextHotkeyDisabled;

        /// <summary>
        /// 注册全局快捷键
        /// </summary>
        /// <param name="hotkeyName">快捷键名称</param>
        /// <param name="key">按键</param>
        /// <param name="modifiers">修饰键</param>
        /// <param name="action">执行动作</param>
        /// <returns>是否注册成功</returns>
        public bool RegisterHotkey(string hotkeyName, Key key, ModifierKeys modifiers, Action action)
        {
            try
            {
                if (_isDisposed)
                    return false;

                if (!string.IsNullOrEmpty(hotkeyName))
                {
                    var enabled = !_configuredHotkeys.TryGetValue(hotkeyName, out var existing)
                                  || existing.Enabled;
                    _configuredHotkeys[hotkeyName] = new HotkeyConfigItem
                    {
                        Name = hotkeyName,
                        Key = key,
                        Modifiers = modifiers,
                        Enabled = enabled
                    };
                    if (!enabled)
                        return false;
                }

                if (!IsGlobalHotkeysEnabled())
                    return false;

                // 检查是否应该注册热键（基于屏幕和模式）
                if (!ShouldRegisterHotkeys() && !_allowContextExemptRegistration)
                {
                    return false;
                }

                // 如果快捷键已存在，先注销
                if (_registeredHotkeys.ContainsKey(hotkeyName))
                {
                    UnregisterHotkey(hotkeyName);
                }
                else
                {
                    try
                    {
                        HotkeyManager.Current.Remove(hotkeyName);
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"[Hotkey] 注册前清理全局热键 {hotkeyName} 的旧注册失败，将直接覆盖: {ex.Message}", LogHelper.LogType.Info);
                    }
                }

                // 创建快捷键信息
                var hotkeyInfo = new HotkeyInfo
                {
                    Name = hotkeyName,
                    Key = key,
                    Modifiers = modifiers,
                    Action = action
                };

                // 注册快捷键
                HotkeyManager.Current.AddOrReplace(hotkeyName, key, modifiers, (sender, e) =>
                {
                    try
                    {
                        // 确保在主线程中执行
                        _mainWindow.Dispatcher.Invoke(() =>
                        {
                            action?.Invoke();
                        });
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"执行快捷键 {hotkeyName} 时出错: {ex.Message}", LogHelper.LogType.Error);
                    }
                });

                _registeredHotkeys[hotkeyName] = hotkeyInfo;

                // 记录注册信息
                var screenInfo = _isMultiScreenMode ? $" (屏幕: {_currentScreen?.DeviceName})" : "";

                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// 注册插件热键（经 IHotkeyService 进来）。与内置热键的差异：
        /// 1. 不做「鼠标模式/多屏焦点」上下文门控——插件热键多对应硬件按钮等常驻场景，
        ///    若启动初始化时恰处鼠标模式，按旧逻辑会全部注册失败；
        /// 2. 登记进 _pluginHotkeyIds，上下文刷新（UnregisterAllHotkeys() 默认路径）不会将其清除；
        /// 3. 请求定义保存在 _pluginHotkeyRequests，总开关或插件选项切换后可自动恢复。
        /// </summary>
        public bool RegisterPluginHotkey(string hotkeyName, Key key, ModifierKeys modifiers, Action action)
        {
            try
            {
                if (_isDisposed || string.IsNullOrEmpty(hotkeyName) || action == null)
                    return false;
                var hotkeyInfo = new HotkeyInfo
                {
                    Name = hotkeyName,
                    Key = key,
                    Modifiers = modifiers,
                    Action = action
                };
                _pluginHotkeyRequests[hotkeyName] = hotkeyInfo;

                if (!IsPluginHotkeyRegistrationEnabled())
                {
                    RemoveActivePluginHotkey(hotkeyName);
                    return false;
                }

                return TryRegisterPluginHotkey(hotkeyInfo);
            }
            catch (Exception ex)
            {
                // 诊断日志：之前静默吞掉异常，插件热键全部失败时无任何线索。
                var inner = ex;
                var chain = new StringBuilder();
                while (inner != null)
                {
                    chain.Append($"[{inner.GetType().Name}] {inner.Message} ");
                    inner = inner.InnerException;
                }
                LogHelper.WriteLogToFile(
                    $"注册插件热键 {hotkeyName} ({modifiers}+{key}) 失败: {chain}",
                    LogHelper.LogType.Error);
                return false;
            }
        }

        /// <summary>
        /// 注销指定快捷键
        /// </summary>
        /// <param name="hotkeyName">快捷键名称</param>
        /// <returns>是否注销成功</returns>
        public bool UnregisterHotkey(string hotkeyName)
        {
            try
            {
                if (_isDisposed || string.IsNullOrEmpty(hotkeyName))
                    return false;

                var hadRequest = _pluginHotkeyRequests.Remove(hotkeyName);
                if (!_registeredHotkeys.ContainsKey(hotkeyName))
                    return hadRequest;

                HotkeyManager.Current.Remove(hotkeyName);
                _registeredHotkeys.Remove(hotkeyName);
                _pluginHotkeyIds.Remove(hotkeyName);
                return true;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"注销全局快捷键 {hotkeyName} 失败: {ex.Message}", LogHelper.LogType.Error);
                return false;
            }
        }

        /// <summary>
        /// 注销所有快捷键
        /// </summary>
        public void UnregisterAllHotkeys()
        {
            // 默认仅注销内置快捷键：上下文刷新（模式/屏幕切换）时保留插件热键，
            // 否则插件热键会被静默清除且无人负责恢复
            UnregisterAllHotkeys(false);
        }

        /// <summary>
        /// 注销快捷键。includePluginHotkeys=false 时仅注销内置快捷键（上下文刷新路径）；
        /// true 时连同当前已注册的插件热键一并注销；插件请求仍保留，重新启用后可以恢复。
        /// </summary>
        public void UnregisterAllHotkeys(bool includePluginHotkeys)
        {
            try
            {
                if (_isDisposed)
                    return;

                var namesToRemove = new List<string>();
                foreach (var hotkeyName in _registeredHotkeys.Keys)
                {
                    if (includePluginHotkeys || !_pluginHotkeyIds.Contains(hotkeyName))
                        namesToRemove.Add(hotkeyName);
                }

                foreach (var hotkeyName in namesToRemove)
                {
                    try
                    {
                        HotkeyManager.Current.Remove(hotkeyName);
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"注销快捷键 {hotkeyName} 时出错: {ex.Message}", LogHelper.LogType.Warning);
                    }

                    _registeredHotkeys.Remove(hotkeyName);
                    _pluginHotkeyIds.Remove(hotkeyName);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"注销所有快捷键时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 检查快捷键是否已注册
        /// </summary>
        /// <param name="hotkeyName">快捷键名称</param>
        /// <returns>是否已注册</returns>
        public bool IsHotkeyRegistered(string hotkeyName)
        {
            return _registeredHotkeys.ContainsKey(hotkeyName);
        }

        /// <summary>
        /// 获取已注册的快捷键列表
        /// </summary>
        /// <returns>快捷键信息列表</returns>
        public List<HotkeyInfo> GetRegisteredHotkeys()
        {
            return new List<HotkeyInfo>(_registeredHotkeys.Values);
        }

        /// <summary>
        /// 获取配置文件中的快捷键信息（不注册，仅用于显示）
        /// </summary>
        /// <returns>配置文件中的快捷键列表</returns>
        public List<HotkeyInfo> GetHotkeysFromConfigFile()
        {
            try
            {
                if (!File.Exists(HotkeyConfigFile))
                {
                    return new List<HotkeyInfo>();
                }

                // 读取配置文件内容
                string jsonContent = File.ReadAllText(HotkeyConfigFile, Encoding.UTF8);
                if (string.IsNullOrEmpty(jsonContent))
                {
                    LogHelper.WriteLogToFile("快捷键配置文件为空", LogHelper.LogType.Warning);
                    return new List<HotkeyInfo>();
                }

                // 反序列化配置
                var config = JsonConvert.DeserializeObject<HotkeyConfig>(jsonContent);
                if (config?.Hotkeys == null || config.Hotkeys.Count == 0)
                {
                    LogHelper.WriteLogToFile("快捷键配置为空或格式错误", LogHelper.LogType.Warning);
                    return new List<HotkeyInfo>();
                }

                // 转换为HotkeyInfo列表（不注册，仅用于显示）
                var hotkeyList = new List<HotkeyInfo>();
                foreach (var hotkeyConfig in config.Hotkeys)
                {
                    hotkeyList.Add(new HotkeyInfo
                    {
                        Name = hotkeyConfig.Name,
                        Key = hotkeyConfig.Key,
                        Modifiers = hotkeyConfig.Modifiers,
                        Enabled = hotkeyConfig.Enabled,
                        Action = null // 不设置动作，仅用于显示
                    });
                }

                return hotkeyList;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"从配置文件读取快捷键信息时出错: {ex.Message}", LogHelper.LogType.Error);
                return new List<HotkeyInfo>();
            }
        }

        /// <summary>
        /// 注册默认快捷键集合
        /// </summary>
        public void RegisterDefaultHotkeys()
        {
            try
            {
                _configuredHotkeys.Clear();
                // 开始注册默认快捷键集合

                // 基本操作快捷键
                RegisterHotkey("Undo", Key.Z, ModifierKeys.Control, () => _mainWindow.SymbolIconUndo_MouseUp(null, null));
                RegisterHotkey("Redo", Key.Y, ModifierKeys.Control, () => _mainWindow.SymbolIconRedo_MouseUp(null, null));
                RegisterHotkey("Clear", Key.E, ModifierKeys.Control, () => _mainWindow.SymbolIconDelete_MouseUp(null, null));
                RegisterHotkey("Paste", Key.V, ModifierKeys.Control, () => _mainWindow.HandleGlobalPaste(null, null));

                // 工具切换快捷键
                RegisterHotkey("SelectTool", Key.S, ModifierKeys.Alt, () => _mainWindow.SwitchToSelectFromHotkey());
                RegisterHotkey("DrawTool", Key.D, ModifierKeys.Alt, () => _mainWindow.PenIcon_Click(null, null));
                RegisterHotkey("EraserTool", Key.E, ModifierKeys.Alt, () => _mainWindow.SwitchToEraserFromHotkey());
                RegisterHotkey("BlackboardTool", Key.B, ModifierKeys.Alt, () => _mainWindow.ImageBlackboard_MouseUp(null, null));
                RegisterHotkey("QuitDrawTool", Key.Q, ModifierKeys.Alt, () => _mainWindow.KeyChangeToQuitDrawTool(null, null));

                // 画笔快捷键 - 使用反射访问penType字段
                RegisterHotkey("Pen1", Key.D1, ModifierKeys.Alt, () => SwitchToPenType(0));
                RegisterHotkey("Pen2", Key.D2, ModifierKeys.Alt, () => SwitchToPenType(1));
                RegisterHotkey("Pen3", Key.D3, ModifierKeys.Alt, () => SwitchToPenType(2));
                RegisterHotkey("Pen4", Key.D4, ModifierKeys.Alt, () => SwitchToPenType(3));
                RegisterHotkey("Pen5", Key.D5, ModifierKeys.Alt, () => SwitchToPenType(4));

                // 功能快捷键
                RegisterHotkey("DrawLine", Key.L, ModifierKeys.Alt, () => _mainWindow.DrawLineFromHotkey());
                RegisterHotkey("Screenshot", Key.C, ModifierKeys.Alt, () => _mainWindow.SaveScreenShotToDesktop());
                RegisterHotkey("QuickDraw", Key.K, ModifierKeys.Alt, () => _mainWindow.OpenQuickDrawFromHotkey());
                RegisterHotkey("Hide", Key.V, ModifierKeys.Alt, () => _mainWindow.SymbolIconEmoji_MouseUp(null, null));

                // 退出快捷键
                RegisterHotkey("Exit", Key.Escape, ModifierKeys.None, () => _mainWindow.KeyExit(null, null));

                // 已注册默认全局快捷键集合
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"注册默认快捷键时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 从配置文件加载快捷键
        /// </summary>
        public void LoadHotkeysFromSettings()
        {
            try
            {
                // 开始从配置文件加载快捷键设置

                // 检查是否应该注册快捷键
                if (!IsGlobalHotkeysEnabled() || !_hotkeysShouldBeRegistered)
                {
                    // 当前状态不允许注册快捷键，跳过加载
                    return;
                }

                // 如果配置文件不存在，先创建默认配置文件
                if (!File.Exists(HotkeyConfigFile))
                {
                    LogHelper.WriteLogToFile($"快捷键配置文件不存在: {HotkeyConfigFile}", LogHelper.LogType.Warning);
                    CreateDefaultConfigFile();
                    RegisterDefaultHotkeys();
                    _hotkeysShouldBeRegistered = true;
                    return;
                }

                // 尝试从配置文件加载
                if (LoadHotkeysFromConfigFile())
                {
                    // 成功从配置文件加载快捷键设置
                    _hotkeysShouldBeRegistered = true;
                }
                else
                {
                    LogHelper.WriteLogToFile("配置文件存在但加载失败，回退到默认快捷键", LogHelper.LogType.Warning);
                    RegisterDefaultHotkeys();
                    _hotkeysShouldBeRegistered = true;
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"从设置加载快捷键时出错: {ex.Message}", LogHelper.LogType.Error);
                // 出错时不自动使用默认快捷键，保持当前状态
            }
        }

        /// <summary>
        /// 保存快捷键配置到设置
        /// </summary>
        public void SaveHotkeysToSettings()
        {
            try
            {

                if (SaveHotkeysToConfigFile())
                {
                }
                else
                {
                    LogHelper.WriteLogToFile("保存快捷键配置失败", LogHelper.LogType.Error);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"保存快捷键配置时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 按当前设置同步内置与插件快捷键。总开关关闭时仅停用内置快捷键，
        /// 插件快捷键是否继续注册由 AllowPluginHotkeysWhenGlobalHotkeysOff 决定。
        /// </summary>
        public void RefreshHotkeyRegistrationFromSettings()
        {
            try
            {
                if (IsGlobalHotkeysEnabled())
                {
                    EnableHotkeyRegistration();
                    UpdateHotkeyStateForToolMode(IsInSelectMode());
                    return;
                }

                _isContextHotkeyDisabled = false;
                _hotkeysShouldBeRegistered = false;
                StopMousePositionTimer();
                UnregisterAllHotkeys(false);
                SynchronizePluginHotkeys();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"按设置刷新快捷键注册状态时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 启用快捷键注册功能
        /// 调用此方法后，快捷键将被允许注册
        /// </summary>
        public void EnableHotkeyRegistration()
        {
            try
            {
                _isContextHotkeyDisabled = false;
                if (!IsGlobalHotkeysEnabled())
                {
                    _hotkeysShouldBeRegistered = false;
                    StopMousePositionTimer();
                    UnregisterAllHotkeys(false);
                    SynchronizePluginHotkeys();
                    return;
                }

                if (!_hotkeysShouldBeRegistered)
                {
                    _hotkeysShouldBeRegistered = true;

                    // 启动鼠标位置监控定时器
                    if (_isMultiScreenMode && _enableScreenSpecificHotkeys && _mousePositionTimer != null)
                    {
                        _mousePositionTimer.Start();
                    }

                    // 根据上下文决定是否立即加载快捷键
                    if (ShouldEnableHotkeysBasedOnContext())
                    {
                        LoadHotkeysFromSettings();
                    }
                }
                else
                {
                    if (!HasRegisteredBuiltInHotkeys())
                    {
                        if (ShouldEnableHotkeysBasedOnContext())
                        {
                            LoadHotkeysFromSettings();
                        }
                    }
                }

                SynchronizePluginHotkeys();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"启用快捷键注册功能时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 显式停用快捷键注册功能（IHotkeyService.DisableRegistration）。
        /// 调用此方法后，包括插件热键在内的所有活动快捷键将被注销，但插件请求仍保留以便恢复。
        /// </summary>
        public void DisableHotkeyRegistration()
        {
            try
            {
                _isContextHotkeyDisabled = false;
                _hotkeysShouldBeRegistered = false;

                StopMousePositionTimer();

                // 鼠标模式可能仍保留绘图热键，显式停用必须无条件注销全部热键。
                UnregisterAllHotkeys(true);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"禁用快捷键注册功能时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 上下文驱动的停用（鼠标模式等模式切换路径专用）：仅注销内置快捷键。
        /// 插件热键（经 RegisterPluginHotkey 注册）按设计不受「鼠标模式/多屏焦点」上下文门控约束，
        /// 若像显式停用一样连它们一起清除，插件不会自动重新注册，
        /// 模式一旦切到鼠标模式（进白板/退出展台都会触发）硬件按钮热键就永久失效。
        /// </summary>
        private void DisableHotkeyRegistrationForContext()
        {
            try
            {
                if (!_hotkeysShouldBeRegistered && !_isContextHotkeyDisabled)
                {
                    return;
                }

                _isContextHotkeyDisabled = true;
                _hotkeysShouldBeRegistered = false;

                // 停止鼠标位置监控定时器
                if (_mousePositionTimer != null && _mousePositionTimer.IsEnabled)
                {
                    _mousePositionTimer.Stop();
                }

                // 仅注销内置快捷键，保留插件热键
                UnregisterAllHotkeys(false);

                if (MainWindow.Settings.Appearance.KeepDrawingHotkeysInMouseMode)
                {
                    RegisterDrawingHotkeysForMouseMode();
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"上下文停用快捷键时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        private void RegisterDrawingHotkeysForMouseMode()
        {
            try
            {
                if (!IsGlobalHotkeysEnabled())
                    return;

                var drawingHotkeys = GetHotkeysFromConfigFile();
                _allowContextExemptRegistration = true;
                foreach (var hotkey in drawingHotkeys)
                {
                    if (!hotkey.Enabled || !DrawingHotkeyNames.Contains(hotkey.Name))
                        continue;

                    var action = GetActionByName(hotkey.Name);
                    if (action != null)
                        RegisterHotkey(hotkey.Name, hotkey.Key, hotkey.Modifiers, action);
                }
            }
            finally
            {
                _allowContextExemptRegistration = false;
            }
        }

        /// <summary>
        /// 根据当前工具模式更新快捷键状态
        /// 在工具切换时调用此方法
        /// </summary>
        /// <param name="isMouseMode">是否为鼠标模式（选择模式）</param>
        public void UpdateHotkeyStateForToolMode(bool isMouseMode)
        {
            try
            {
                if (!IsGlobalHotkeysEnabled())
                {
                    _isContextHotkeyDisabled = false;
                    _hotkeysShouldBeRegistered = false;
                    StopMousePositionTimer();
                    UnregisterAllHotkeys(false);
                    return;
                }

                if (isMouseMode)
                {
                    // 检查设置中是否允许在鼠标模式下启用快捷键
                    if (MainWindow.Settings.Appearance.EnableHotkeysInMouseMode)
                    {
                        // 如果设置允许，则在鼠标模式下也启用快捷键
                        EnableHotkeyRegistration();

                        if (_hotkeysShouldBeRegistered && !HasRegisteredBuiltInHotkeys())
                        {
                            LoadHotkeysFromSettings();
                        }
                    }
                    else
                    {
                        // 鼠标模式下禁用内置快捷键，让键盘操作放行。
                        // 插件热键（硬件按钮等常驻场景）不参与上下文门控，必须保留注册，
                        // 否则进白板/退出展台引发的一次模式切换就会让它们永久失效。
                        DisableHotkeyRegistrationForContext();
                    }
                }
                else
                {
                    // 非鼠标模式下启用快捷键
                    EnableHotkeyRegistration();

                    if (_hotkeysShouldBeRegistered && !HasRegisteredBuiltInHotkeys())
                    {
                        LoadHotkeysFromSettings();
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"更新快捷键状态时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 更新快捷键配置
        /// </summary>
        /// <param name="hotkeyName">快捷键名称</param>
        /// <param name="key">新按键</param>
        /// <param name="modifiers">新修饰键</param>
        /// <returns>是否更新成功</returns>
        public bool UpdateHotkey(string hotkeyName, Key key, ModifierKeys modifiers)
        {
            try
            {
                if (_pluginHotkeyRequests.TryGetValue(hotkeyName, out var pluginHotkey))
                {
                    var updatedPluginHotkey = new HotkeyInfo
                    {
                        Name = hotkeyName,
                        Key = key,
                        Modifiers = modifiers,
                        Action = pluginHotkey.Action
                    };
                    _pluginHotkeyRequests[hotkeyName] = updatedPluginHotkey;

                    if (!IsPluginHotkeyRegistrationEnabled())
                    {
                        RemoveActivePluginHotkey(hotkeyName);
                        return true;
                    }

                    return TryRegisterPluginHotkey(updatedPluginHotkey);
                }

                if (!_registeredHotkeys.ContainsKey(hotkeyName))
                {
                    LogHelper.WriteLogToFile($"快捷键 {hotkeyName} 不存在，无法更新", LogHelper.LogType.Warning);
                    return false;
                }

                // 获取原有的动作
                var originalAction = _registeredHotkeys[hotkeyName].Action;

                // 注销原有快捷键
                UnregisterHotkey(hotkeyName);

                // 注册新的快捷键
                var success = RegisterHotkey(hotkeyName, key, modifiers, originalAction);

                if (success)
                {
                    // 自动保存配置
                    SaveHotkeysToSettings();
                }

                return success;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"更新快捷键 {hotkeyName} 时出错: {ex.Message}", LogHelper.LogType.Error);
                return false;
            }
        }

        /// <summary>
        /// 设置单个内置快捷键是否启用。禁用时立即注销，启用时按当前总开关与模式注册。
        /// </summary>
        public bool SetHotkeyEnabled(string hotkeyName, bool enabled,
            Key key = Key.None, ModifierKeys modifiers = ModifierKeys.None)
        {
            try
            {
                if (_isDisposed || string.IsNullOrEmpty(hotkeyName))
                    return false;
                var action = GetActionByName(hotkeyName);
                if (action == null)
                    return false;

                if (!_configuredHotkeys.TryGetValue(hotkeyName, out var configuredHotkey))
                {
                    if (key == Key.None)
                    {
                        LogHelper.WriteLogToFile($"快捷键 {hotkeyName} 不在配置中，无法切换启用状态",
                            LogHelper.LogType.Warning);
                        return false;
                    }

                    configuredHotkey = new HotkeyConfigItem
                    {
                        Name = hotkeyName,
                        Key = key,
                        Modifiers = modifiers,
                        Enabled = enabled
                    };
                    _configuredHotkeys[hotkeyName] = configuredHotkey;
                }

                configuredHotkey.Enabled = enabled;
                if (!enabled)
                {
                    UnregisterHotkey(hotkeyName);
                }
                else
                {
                    var previousContextExempt = _allowContextExemptRegistration;
                    var contextExempt = _isContextHotkeyDisabled
                                        && DrawingHotkeyNames.Contains(hotkeyName)
                                        && MainWindow.Settings?.Appearance?.KeepDrawingHotkeysInMouseMode == true;
                    _allowContextExemptRegistration = previousContextExempt || contextExempt;
                    try
                    {
                        RegisterHotkey(hotkeyName, configuredHotkey.Key, configuredHotkey.Modifiers, action);
                    }
                    finally
                    {
                        _allowContextExemptRegistration = previousContextExempt;
                    }
                }

                SaveHotkeysToSettings();
                return true;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"切换快捷键 {hotkeyName} 启用状态时出错: {ex.Message}",
                    LogHelper.LogType.Error);
                return false;
            }
        }

        /// <summary>
        /// 启用基于屏幕的热键注册
        /// </summary>
        public void EnableScreenSpecificHotkeys()
        {
            try
            {
                _enableScreenSpecificHotkeys = true;

                // 如果当前在多屏幕环境下，刷新热键注册
                if (_isMultiScreenMode)
                {
                    RefreshHotkeysForCurrentScreen();
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"启用基于屏幕的热键注册时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 禁用基于屏幕的热键注册
        /// </summary>
        public void DisableScreenSpecificHotkeys()
        {
            try
            {
                _enableScreenSpecificHotkeys = false;

                // 重新注册热键（全局模式）
                if (_hotkeysShouldBeRegistered)
                {
                    RefreshHotkeysForCurrentScreen();
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"禁用基于屏幕的热键注册时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 刷新多屏相关设置（开关和跟随鼠标策略）。
        /// </summary>
        public void RefreshMultiScreenSettings()
        {
            try
            {
                var advanced = MainWindow.Settings.Advanced;
                _isMultiScreenMode = advanced.EnableMultiScreenSupport && ScreenDetectionHelper.HasMultipleScreens();
                _enableScreenSpecificHotkeys = _isMultiScreenMode;

                if (_isMultiScreenMode)
                {
                    _currentScreen = advanced.FollowMouseForScreenSelection
                        ? Screen.FromPoint(Control.MousePosition)
                        : ScreenDetectionHelper.GetWindowScreen(_mainWindow);
                }
                else
                {
                    _currentScreen = ScreenDetectionHelper.GetPrimaryScreen();
                }

                RefreshHotkeysForCurrentScreen();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"刷新多屏设置时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 获取当前屏幕信息
        /// </summary>
        /// <returns>当前屏幕信息</returns>
        public string GetCurrentScreenInfo()
        {
            try
            {
                if (_isMultiScreenMode && _currentScreen != null)
                {
                    return $"多屏幕环境 - 当前屏幕: {_currentScreen.DeviceName} ({_currentScreen.Bounds.Width}x{_currentScreen.Bounds.Height})";
                }
                else
                {
                    return "单屏幕环境";
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"获取当前屏幕信息时出错: {ex.Message}", LogHelper.LogType.Error);
                return "无法获取屏幕信息";
            }
        }

        /// <summary>
        /// 检查是否启用了基于屏幕的热键注册
        /// </summary>
        /// <returns>是否启用</returns>
        public bool IsScreenSpecificHotkeysEnabled()
        {
            return _enableScreenSpecificHotkeys && _isMultiScreenMode;
        }

        /// <summary>
        /// 手动刷新当前屏幕的热键注册
        /// </summary>
        public void RefreshCurrentScreenHotkeys()
        {
            try
            {
                RefreshHotkeysForCurrentScreen();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"刷新当前屏幕热键时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }
        #endregion

        #region Private Helper Methods
        private bool HasRegisteredBuiltInHotkeys()
        {
            foreach (var hotkeyName in _registeredHotkeys.Keys)
            {
                if (!_pluginHotkeyIds.Contains(hotkeyName))
                    return true;
            }

            return false;
        }

        private static bool IsPluginHotkeyRegistrationEnabled()
        {
            var appearance = MainWindow.Settings?.Appearance;
            return appearance?.EnableGlobalHotkeys == true
                   || appearance?.AllowPluginHotkeysWhenGlobalHotkeysOff == true;
        }

        private bool TryRegisterPluginHotkey(HotkeyInfo hotkeyInfo)
        {
            if (_isDisposed || hotkeyInfo == null || string.IsNullOrEmpty(hotkeyInfo.Name))
                return false;

            // 同名热键已存在时先移除，再注册。
            if (_registeredHotkeys.ContainsKey(hotkeyInfo.Name))
            {
                try
                {
                    HotkeyManager.Current.Remove(hotkeyInfo.Name);
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile(
                        $"[Hotkey] 注册插件热键前清理同名全局热键 {hotkeyInfo.Name} 失败，将直接覆盖: {ex.Message}",
                        LogHelper.LogType.Info);
                }

                _registeredHotkeys.Remove(hotkeyInfo.Name);
                _pluginHotkeyIds.Remove(hotkeyInfo.Name);
            }

            var action = hotkeyInfo.Action;
            HotkeyManager.Current.AddOrReplace(hotkeyInfo.Name, hotkeyInfo.Key, hotkeyInfo.Modifiers,
                (sender, e) =>
                {
                    try
                    {
                        // 确保在主线程中执行
                        _mainWindow.Dispatcher.Invoke(() =>
                        {
                            action?.Invoke();
                        });
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile(
                            $"执行快捷键 {hotkeyInfo.Name} 时出错: {ex.Message}",
                            LogHelper.LogType.Error);
                    }
                });

            _registeredHotkeys[hotkeyInfo.Name] = hotkeyInfo;
            _pluginHotkeyIds.Add(hotkeyInfo.Name);
            return true;
        }

        private void RemoveActivePluginHotkey(string hotkeyName)
        {
            if (!_pluginHotkeyIds.Contains(hotkeyName))
                return;

            try
            {
                HotkeyManager.Current.Remove(hotkeyName);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"注销插件快捷键 {hotkeyName} 时出错: {ex.Message}", LogHelper.LogType.Warning);
            }

            _registeredHotkeys.Remove(hotkeyName);
            _pluginHotkeyIds.Remove(hotkeyName);
        }

        private void UnregisterActivePluginHotkeys()
        {
            var activePluginNames = new List<string>();
            foreach (var hotkeyName in _registeredHotkeys.Keys)
            {
                if (_pluginHotkeyIds.Contains(hotkeyName))
                    activePluginNames.Add(hotkeyName);
            }

            foreach (var hotkeyName in activePluginNames)
                RemoveActivePluginHotkey(hotkeyName);
        }

        private void SynchronizePluginHotkeys()
        {
            if (_isDisposed)
                return;

            // 清理被插件卸载清理器或外部路径移除后遗留的活动 ID。
            var stalePluginNames = new List<string>();
            foreach (var hotkeyName in _pluginHotkeyIds)
            {
                if (!_registeredHotkeys.ContainsKey(hotkeyName))
                    stalePluginNames.Add(hotkeyName);
            }
            foreach (var hotkeyName in stalePluginNames)
                _pluginHotkeyIds.Remove(hotkeyName);

            if (!IsPluginHotkeyRegistrationEnabled())
            {
                UnregisterActivePluginHotkeys();
                return;
            }

            foreach (var hotkeyInfo in new List<HotkeyInfo>(_pluginHotkeyRequests.Values))
            {
                if (_pluginHotkeyIds.Contains(hotkeyInfo.Name)
                    && _registeredHotkeys.TryGetValue(hotkeyInfo.Name, out var active)
                    && active.Key == hotkeyInfo.Key
                    && active.Modifiers == hotkeyInfo.Modifiers
                    && ReferenceEquals(active.Action, hotkeyInfo.Action))
                {
                    continue;
                }

                TryRegisterPluginHotkey(hotkeyInfo);
            }
        }

        private void StopMousePositionTimer()
        {
            if (_mousePositionTimer != null && _mousePositionTimer.IsEnabled)
                _mousePositionTimer.Stop();
        }

        /// <summary>
        /// 初始化多屏幕支持
        /// </summary>
        private void InitializeMultiScreenSupport()
        {
            try
            {
                var advanced = MainWindow.Settings.Advanced;
                _isMultiScreenMode = advanced.EnableMultiScreenSupport && ScreenDetectionHelper.HasMultipleScreens();
                _enableScreenSpecificHotkeys = _isMultiScreenMode;

                if (_isMultiScreenMode)
                {
                    _currentScreen = advanced.FollowMouseForScreenSelection
                        ? Screen.FromPoint(Control.MousePosition)
                        : ScreenDetectionHelper.GetWindowScreen(_mainWindow);

                    // 监听窗口位置变化事件
                    _mainWindow.LocationChanged += OnWindowLocationChanged;

                    // 初始化智能热键管理
                    InitializeSmartHotkeyManagement();
                }
                else
                {
                    _currentScreen = ScreenDetectionHelper.GetPrimaryScreen();
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"初始化多屏幕支持时出错: {ex.Message}", LogHelper.LogType.Error);
                _isMultiScreenMode = false;
                _currentScreen = ScreenDetectionHelper.GetPrimaryScreen();
            }
        }

        /// <summary>
        /// 初始化智能热键管理
        /// </summary>
        private void InitializeSmartHotkeyManagement()
        {
            try
            {
                // 监听窗口焦点事件
                _mainWindow.GotFocus += OnWindowGotFocus;
                _mainWindow.LostFocus += OnWindowLostFocus;

                // 监听鼠标进入/离开事件
                _mainWindow.MouseEnter += OnMouseEnterWindow;
                _mainWindow.MouseLeave += OnMouseLeaveWindow;

                // 初始化鼠标位置监控定时器
                _mousePositionTimer = new System.Windows.Threading.DispatcherTimer();
                _mousePositionTimer.Interval = TimeSpan.FromMilliseconds(500); // 每500ms检查一次
                _mousePositionTimer.Tick += OnMousePositionTimerTick;

            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"初始化热键管理时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 窗口位置变化事件处理
        /// </summary>
        private void OnWindowLocationChanged(object sender, EventArgs e)
        {
            try
            {
                if (!_isMultiScreenMode || !_enableScreenSpecificHotkeys)
                    return;

                if (MainWindow.Settings.Advanced.FollowMouseForScreenSelection)
                    return;

                var newScreen = ScreenDetectionHelper.GetWindowScreen(_mainWindow);
                if (newScreen != null && newScreen != _currentScreen)
                {
                    _currentScreen = newScreen;

                    // 重新注册热键以适应新屏幕
                    RefreshHotkeysForCurrentScreen();
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"处理窗口位置变化时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 为当前屏幕刷新热键注册
        /// </summary>
        private void RefreshHotkeysForCurrentScreen()
        {
            try
            {
                if (!_hotkeysShouldBeRegistered)
                    return;

                // 注销所有现有热键
                UnregisterAllHotkeys();

                // 重新注册热键
                LoadHotkeysFromSettings();

            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"刷新当前屏幕热键时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 窗口获得焦点事件处理
        /// </summary>
        private void OnWindowGotFocus(object sender, RoutedEventArgs e)
        {
            try
            {
                _isWindowFocused = true;
                UpdateHotkeyStateBasedOnContext();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"处理窗口获得焦点事件时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 窗口失去焦点事件处理
        /// </summary>
        private void OnWindowLostFocus(object sender, RoutedEventArgs e)
        {
            try
            {
                _isWindowFocused = false;
                UpdateHotkeyStateBasedOnContext();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"处理窗口失去焦点事件时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 鼠标进入窗口事件处理
        /// </summary>
        private void OnMouseEnterWindow(object sender, System.Windows.Input.MouseEventArgs e)
        {
            try
            {
                _isMouseOverWindow = true;
                UpdateHotkeyStateBasedOnContext();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"处理鼠标进入窗口事件时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 鼠标离开窗口事件处理
        /// </summary>
        private void OnMouseLeaveWindow(object sender, System.Windows.Input.MouseEventArgs e)
        {
            try
            {
                _isMouseOverWindow = false;
                UpdateHotkeyStateBasedOnContext();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"处理鼠标离开窗口事件时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 鼠标位置定时器事件处理
        /// </summary>
        private void OnMousePositionTimerTick(object sender, EventArgs e)
        {
            try
            {
                if (!_isMultiScreenMode || !_enableScreenSpecificHotkeys)
                    return;

                var mousePosition = Control.MousePosition;
                var mouseScreen = Screen.FromPoint(mousePosition);

                if (MainWindow.Settings.Advanced.FollowMouseForScreenSelection &&
                    mouseScreen != null &&
                    mouseScreen != _currentScreen)
                {
                    _currentScreen = mouseScreen;
                    RefreshHotkeysForCurrentScreen();
                }

                // 无论屏幕是否变化，都检查热键状态
                // 这样可以确保热键状态始终与当前上下文保持一致
                bool shouldEnableHotkeys = ShouldEnableHotkeysBasedOnContext();
                bool currentlyHasHotkeys = HasRegisteredBuiltInHotkeys();

                if (shouldEnableHotkeys && !currentlyHasHotkeys)
                {
                    UpdateHotkeyStateBasedOnContext();
                }
                else if (!shouldEnableHotkeys && currentlyHasHotkeys)
                {
                    UpdateHotkeyStateBasedOnContext();
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"处理鼠标位置定时器事件时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 根据上下文更新热键状态
        /// </summary>
        private void UpdateHotkeyStateBasedOnContext()
        {
            try
            {
                if (!_hotkeysShouldBeRegistered)
                    return;

                bool shouldEnableHotkeys = ShouldEnableHotkeysBasedOnContext();
                bool currentlyHasHotkeys = HasRegisteredBuiltInHotkeys();

                if (shouldEnableHotkeys && !currentlyHasHotkeys)
                {
                    // 需要注册快捷键
                    LoadHotkeysFromSettings();
                }
                else if (!shouldEnableHotkeys && currentlyHasHotkeys)
                {
                    // 需要注销快捷键
                    UnregisterAllHotkeys();
                }
                // 如果状态没有变化，则不进行任何操作
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"根据上下文更新热键状态时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 检查是否应该注册热键（基于屏幕和模式）
        /// </summary>
        /// <returns>是否应该注册热键</returns>
        private bool ShouldRegisterHotkeys()
        {
            try
            {
                // 总开关关闭或上下文禁用时不注册
                if (!IsGlobalHotkeysEnabled() || !_hotkeysShouldBeRegistered)
                    return false;

                // 如果启用基于屏幕的热键注册
                if (_enableScreenSpecificHotkeys && _isMultiScreenMode)
                {
                    return ShouldEnableHotkeysBasedOnContext();
                }

                return true;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"检查是否应该注册热键时出错: {ex.Message}", LogHelper.LogType.Error);
                return true; // 出错时默认注册
            }
        }

        /// <summary>
        /// 根据上下文检查是否应该启用热键
        /// </summary>
        /// <returns>是否应该启用热键</returns>
        private bool ShouldEnableHotkeysBasedOnContext()
        {
            try
            {
                if (!IsGlobalHotkeysEnabled())
                    return false;

                // 检查当前是否处于鼠标模式
                bool isMouseMode = IsInSelectMode();

                if (isMouseMode)
                {
                    // 鼠标模式下，根据设置决定是否启用快捷键
                    return MainWindow.Settings.Appearance.EnableHotkeysInMouseMode;
                }
                else
                {
                    // 非鼠标模式下，需要检查焦点和屏幕位置

                    // 策略1：鼠标在窗口上时启用热键（最高优先级）
                    if (_isMouseOverWindow)
                    {
                        return true;
                    }

                    // 策略2：在多屏幕环境下，检查鼠标是否在当前窗口所在的屏幕上
                    if (_isMultiScreenMode && _enableScreenSpecificHotkeys)
                    {
                        var mousePosition = Control.MousePosition;
                        var mouseScreen = Screen.FromPoint(mousePosition);

                        if (mouseScreen == _currentScreen)
                        {
                            return true;
                        }
                        else
                        {
                            return false;
                        }
                    }

                    // 策略3：单屏幕环境下，窗口有焦点时启用热键
                    if (_isWindowFocused)
                    {
                        return true;
                    }

                    // 策略4：如果以上都不满足，但在非鼠标模式下，仍然启用快捷键
                    // 这样可以确保在批注模式下快捷键始终可用
                    return true;
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"检查是否应该启用热键时出错: {ex.Message}", LogHelper.LogType.Error);
                return true; // 出错时默认启用
            }
        }

        /// <summary>
        /// 切换到指定笔类型
        /// </summary>
        /// <param name="penTypeIndex">笔类型索引</param>
        private void SwitchToPenType(int penTypeIndex)
        {
            try
            {
                var switchMethod = _mainWindow.GetType().GetMethod(
                    penTypeIndex == 2 ? "SwitchToLaserPen" : (penTypeIndex == 1 ? "SwitchToHighlighterPen" : "SwitchToDefaultPen"),
                    BindingFlags.NonPublic | BindingFlags.Instance);

                if (switchMethod != null)
                {
                    switchMethod.Invoke(_mainWindow, new object[] { null, null });
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"切换到笔类型{penTypeIndex}时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 确保配置文件存在，如果不存在则创建
        /// </summary>
        private void EnsureConfigFileExists()
        {
            try
            {
                // 如果配置文件不存在，创建默认配置文件
                if (!File.Exists(HotkeyConfigFile))
                {
                    CreateDefaultConfigFile();
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"确保快捷键配置文件存在时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        private void LoadConfiguredHotkeysFromFile()
        {
            _configuredHotkeys.Clear();
            foreach (var hotkey in GetHotkeysFromConfigFile())
            {
                if (string.IsNullOrEmpty(hotkey.Name)) continue;
                _configuredHotkeys[hotkey.Name] = new HotkeyConfigItem
                {
                    Name = hotkey.Name,
                    Key = hotkey.Key,
                    Modifiers = hotkey.Modifiers,
                    Enabled = hotkey.Enabled
                };
            }
        }

        /// <summary>
        /// 创建默认的快捷键配置文件
        /// </summary>
        private void CreateDefaultConfigFile()
        {
            try
            {
                // 确保配置目录存在
                string configDir = Path.GetDirectoryName(HotkeyConfigFile);
                if (!Directory.Exists(configDir))
                {
                    Directory.CreateDirectory(configDir);
                }

                // 创建默认配置对象
                var config = new HotkeyConfig
                {
                    Version = "1.0",
                    LastModified = DateTime.Now,
                    Hotkeys = new List<HotkeyConfigItem>()
                };

                // 添加默认快捷键配置
                config.Hotkeys.AddRange(new[]
                {
                    new HotkeyConfigItem { Name = "Undo", Key = Key.Z, Modifiers = ModifierKeys.Control },
                    new HotkeyConfigItem { Name = "Redo", Key = Key.Y, Modifiers = ModifierKeys.Control },
                    new HotkeyConfigItem { Name = "Clear", Key = Key.E, Modifiers = ModifierKeys.Control },
                    new HotkeyConfigItem { Name = "Paste", Key = Key.V, Modifiers = ModifierKeys.Control },
                    new HotkeyConfigItem { Name = "SelectTool", Key = Key.S, Modifiers = ModifierKeys.Alt },
                    new HotkeyConfigItem { Name = "DrawTool", Key = Key.D, Modifiers = ModifierKeys.Alt },
                    new HotkeyConfigItem { Name = "EraserTool", Key = Key.E, Modifiers = ModifierKeys.Alt },
                    new HotkeyConfigItem { Name = "BlackboardTool", Key = Key.B, Modifiers = ModifierKeys.Alt },
                    new HotkeyConfigItem { Name = "QuitDrawTool", Key = Key.Q, Modifiers = ModifierKeys.Alt },
                    new HotkeyConfigItem { Name = "Pen1", Key = Key.D1, Modifiers = ModifierKeys.Alt },
                    new HotkeyConfigItem { Name = "Pen2", Key = Key.D2, Modifiers = ModifierKeys.Alt },
                    new HotkeyConfigItem { Name = "Pen3", Key = Key.D3, Modifiers = ModifierKeys.Alt },
                    new HotkeyConfigItem { Name = "Pen4", Key = Key.D4, Modifiers = ModifierKeys.Alt },
                    new HotkeyConfigItem { Name = "Pen5", Key = Key.D5, Modifiers = ModifierKeys.Alt },
                    new HotkeyConfigItem { Name = "DrawLine", Key = Key.L, Modifiers = ModifierKeys.Alt },
                    new HotkeyConfigItem { Name = "Screenshot", Key = Key.C, Modifiers = ModifierKeys.Alt },
                    new HotkeyConfigItem { Name = "QuickDraw", Key = Key.K, Modifiers = ModifierKeys.Alt },
                    new HotkeyConfigItem { Name = "Hide", Key = Key.V, Modifiers = ModifierKeys.Alt },
                    new HotkeyConfigItem { Name = "Exit", Key = Key.Escape, Modifiers = ModifierKeys.None }
                });

                // 序列化为JSON
                var settings = new JsonSerializerSettings
                {
                    Formatting = Formatting.Indented
                };

                string jsonContent = JsonConvert.SerializeObject(config, settings);

                // 写入配置文件
                File.WriteAllText(HotkeyConfigFile, jsonContent, Encoding.UTF8);

            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"创建默认快捷键配置文件时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 从配置文件加载快捷键设置
        /// </summary>
        /// <returns>是否加载成功</returns>
        private bool LoadHotkeysFromConfigFile()
        {
            try
            {
                if (!File.Exists(HotkeyConfigFile))
                {
                    LogHelper.WriteLogToFile($"快捷键配置文件不存在: {HotkeyConfigFile}", LogHelper.LogType.Warning);
                    return false;
                }

                // 读取配置文件内容
                string jsonContent = File.ReadAllText(HotkeyConfigFile, Encoding.UTF8);
                if (string.IsNullOrEmpty(jsonContent))
                {
                    LogHelper.WriteLogToFile("快捷键配置文件为空", LogHelper.LogType.Warning);
                    return false;
                }

                // 反序列化配置
                var config = JsonConvert.DeserializeObject<HotkeyConfig>(jsonContent);
                if (config?.Hotkeys == null || config.Hotkeys.Count == 0)
                {
                    LogHelper.WriteLogToFile("快捷键配置为空或格式错误", LogHelper.LogType.Warning);
                    return false;
                }

                _configuredHotkeys.Clear();
                foreach (var hotkeyConfig in config.Hotkeys)
                {
                    if (string.IsNullOrEmpty(hotkeyConfig.Name)) continue;
                    _configuredHotkeys[hotkeyConfig.Name] = new HotkeyConfigItem
                    {
                        Name = hotkeyConfig.Name,
                        Key = hotkeyConfig.Key,
                        Modifiers = hotkeyConfig.Modifiers,
                        Enabled = hotkeyConfig.Enabled
                    };
                }

                // 注册配置中的快捷键
                int successCount = 0;
                int recognizedCount = 0;
                foreach (var hotkeyConfig in config.Hotkeys)
                {
                    try
                    {
                        // 根据快捷键名称获取对应的动作
                        var action = GetActionByName(hotkeyConfig.Name);
                        if (action != null)
                        {
                            recognizedCount++;
                            if (!hotkeyConfig.Enabled)
                                continue;
                            if (RegisterHotkey(hotkeyConfig.Name, hotkeyConfig.Key, hotkeyConfig.Modifiers, action))
                            {
                                successCount++;
                            }
                        }
                        else
                        {
                            LogHelper.WriteLogToFile($"未找到快捷键 {hotkeyConfig.Name} 对应的动作", LogHelper.LogType.Warning);
                        }
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"注册快捷键 {hotkeyConfig.Name} 时出错: {ex.Message}", LogHelper.LogType.Error);
                    }
                }

                // 旧版 HotkeyConfig.json 无「快抽」项时补注册默认组合，避免升级后无快捷键
                if (successCount > 0 && !IsHotkeyRegistered("QuickDraw"))
                {
                    var quickDrawAction = GetActionByName("QuickDraw");
                    if (quickDrawAction != null && RegisterHotkey("QuickDraw", Key.K, ModifierKeys.Alt, quickDrawAction))
                        successCount++;
                }

                if (recognizedCount > 0)
                {
                    _hotkeysShouldBeRegistered = true;
                }
                return recognizedCount > 0;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"从配置文件加载快捷键时出错: {ex.Message}", LogHelper.LogType.Error);
                return false;
            }
        }

        /// <summary>
        /// 保存快捷键配置到配置文件
        /// </summary>
        /// <returns>是否保存成功</returns>
        private bool SaveHotkeysToConfigFile()
        {
            try
            {
                // 确保配置目录存在
                string configDir = Path.GetDirectoryName(HotkeyConfigFile);
                if (!Directory.Exists(configDir))
                {
                    Directory.CreateDirectory(configDir);
                }

                // 创建配置对象
                var config = new HotkeyConfig
                {
                    Version = "1.0",
                    LastModified = DateTime.Now,
                    Hotkeys = new List<HotkeyConfigItem>()
                };

                // 配置项和“当前是否已注册”解耦：鼠标模式/暂停期间也不会把用户配置写空。
                if (_configuredHotkeys.Count > 0)
                {
                    foreach (var hotkey in _configuredHotkeys.Values)
                    {
                        config.Hotkeys.Add(new HotkeyConfigItem
                        {
                            Name = hotkey.Name,
                            Key = hotkey.Key,
                            Modifiers = hotkey.Modifiers,
                            Enabled = hotkey.Enabled
                        });
                    }
                }
                else
                {
                    foreach (var hotkey in _registeredHotkeys.Values)
                    {
                        config.Hotkeys.Add(new HotkeyConfigItem
                        {
                            Name = hotkey.Name,
                            Key = hotkey.Key,
                            Modifiers = hotkey.Modifiers,
                            Enabled = hotkey.Enabled
                        });
                    }
                }

                if (config.Hotkeys.Count == 0 && File.Exists(HotkeyConfigFile))
                {
                    // 没有任何活动配置时保留原文件，绝不把已有快捷键覆盖成空数组。
                    return true;
                }

                // 序列化为JSON
                var settings = new JsonSerializerSettings
                {
                    Formatting = Formatting.Indented
                };

                string jsonContent = JsonConvert.SerializeObject(config, settings);

                // 直接写入原文件，覆盖原有内容
                File.WriteAllText(HotkeyConfigFile, jsonContent, Encoding.UTF8);

                return true;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"保存快捷键配置到配置文件时出错: {ex.Message}", LogHelper.LogType.Error);
                return false;
            }
        }

        /// <summary>
        /// 根据快捷键名称获取对应的动作
        /// </summary>
        /// <param name="hotkeyName">快捷键名称</param>
        /// <returns>对应的动作，如果不存在则返回null</returns>
        private Action GetActionByName(string hotkeyName)
        {
            try
            {
                switch (hotkeyName)
                {
                    case "Undo":
                        return () => _mainWindow.SymbolIconUndo_MouseUp(null, null);
                    case "Redo":
                        return () => _mainWindow.SymbolIconRedo_MouseUp(null, null);
                    case "Clear":
                        return () => _mainWindow.SymbolIconDelete_MouseUp(null, null);
                    case "Paste":
                        return () => _mainWindow.HandleGlobalPaste(null, null);
                    case "SelectTool":
                        return () => _mainWindow.SwitchToSelectFromHotkey();
                    case "DrawTool":
                        return () => _mainWindow.PenIcon_Click(null, null);
                    case "EraserTool":
                        return () => _mainWindow.SwitchToEraserFromHotkey();
                    case "BlackboardTool":
                        return () => _mainWindow.ImageBlackboard_MouseUp(null, null);
                    case "QuitDrawTool":
                        return () => _mainWindow.KeyChangeToQuitDrawTool(null, null);
                    case "Pen1":
                        return () => SwitchToPenType(0);
                    case "Pen2":
                        return () => SwitchToPenType(1);
                    case "Pen3":
                        return () => SwitchToPenType(2);
                    case "Pen4":
                        return () => SwitchToPenType(3);
                    case "Pen5":
                        return () => SwitchToPenType(4);
                    case "DrawLine":
                        return () => _mainWindow.DrawLineFromHotkey();
                    case "Screenshot":
                        return () => _mainWindow.SaveScreenShotToDesktop();
                    case "QuickDraw":
                        return () => _mainWindow.OpenQuickDrawFromHotkey();
                    case "Hide":
                        return () => _mainWindow.SymbolIconEmoji_MouseUp(null, null);
                    case "Exit":
                        return () => _mainWindow.KeyExit(null, null);
                    default:
                        LogHelper.WriteLogToFile($"未知的快捷键名称: {hotkeyName}", LogHelper.LogType.Warning);
                        return null;
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"获取快捷键 {hotkeyName} 对应动作时出错: {ex.Message}", LogHelper.LogType.Error);
                return null;
            }
        }

        /// <summary>
        /// 检查当前是否处于鼠标模式（选择模式）
        /// </summary>
        /// <returns>如果处于鼠标模式则返回true（不应该注册快捷键），否则返回false（应该注册快捷键）</returns>
        private bool IsInSelectMode()
        {
            try
            {
                // 以逻辑工具为准：只有“鼠标”工具才是穿透/放行前台按键的鼠标模式。
                // 旧逻辑读取 internal 属性失败后回退到 InkCanvas.EditingMode，启动时默认 Ink
                // 会被误判成批注态，导致一启动就注册全部快捷键。
                return string.Equals(_mainWindow.GetCurrentSelectedMode(), "cursor",
                    StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"检查鼠标模式状态时出错: {ex.Message}", LogHelper.LogType.Warning);
                return false; // 出错时默认允许快捷键
            }
        }


        #endregion

        private static bool IsGlobalHotkeysEnabled()
            => MainWindow.Settings?.Appearance?.EnableGlobalHotkeys == true;

        #region IDisposable Implementation
        public void Dispose()
        {
            if (!_isDisposed)
            {
                // 注销所有快捷键
                UnregisterAllHotkeys(true);

                // 停止定时器
                if (_mousePositionTimer != null)
                {
                    _mousePositionTimer.Stop();
                    _mousePositionTimer = null;
                }

                // 移除事件监听器
                if (_mainWindow != null)
                {
                    if (_isMultiScreenMode)
                    {
                        _mainWindow.LocationChanged -= OnWindowLocationChanged;
                    }

                    _mainWindow.GotFocus -= OnWindowGotFocus;
                    _mainWindow.LostFocus -= OnWindowLostFocus;
                    _mainWindow.MouseEnter -= OnMouseEnterWindow;
                    _mainWindow.MouseLeave -= OnMouseLeaveWindow;
                }

                _isDisposed = true;
            }
        }
        #endregion

        #region Nested Classes
        /// <summary>
        /// 快捷键信息类
        /// </summary>
        public class HotkeyInfo
        {
            public string Name { get; set; }
            public Key Key { get; set; }
            public ModifierKeys Modifiers { get; set; }
            public bool Enabled { get; set; } = true;
            public Action Action { get; set; }

            public override string ToString()
            {
                var modifiersText = Modifiers == ModifierKeys.None ? "" : $"{Modifiers}+";
                return $"{modifiersText}{Key}";
            }
        }

        /// <summary>
        /// 快捷键配置类
        /// </summary>
        private class HotkeyConfig
        {
            public string Version { get; set; }
            public DateTime LastModified { get; set; }
            public List<HotkeyConfigItem> Hotkeys { get; set; }
        }

        /// <summary>
        /// 快捷键配置项类
        /// </summary>
        private class HotkeyConfigItem
        {
            public string Name { get; set; }
            public Key Key { get; set; }
            public ModifierKeys Modifiers { get; set; }
            public bool Enabled { get; set; } = true;
        }
        #endregion
    }
}
