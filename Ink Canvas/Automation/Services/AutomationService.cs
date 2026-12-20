using CommunityToolkit.Mvvm.ComponentModel;
using Ink_Canvas.Helpers;
using Ink_Canvas.WorkflowAutomation.Abstractions;
using Ink_Canvas.WorkflowAutomation.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Linq;

namespace Ink_Canvas.WorkflowAutomation.Services
{
    /// <summary>
    /// 自动化服务，负责管理工作流的生命周期、触发和恢复。
    /// </summary>
    public class AutomationService : ObservableObject, IDisposable
    {
        private readonly string _configsFolderPath;
        private readonly IServiceProvider _serviceProvider;

        public AutomationService(string configsFolderPath, IServiceProvider serviceProvider = null)
        {
            _configsFolderPath = configsFolderPath;
            _serviceProvider = serviceProvider;

            if (!Directory.Exists(_configsFolderPath))
            {
                Directory.CreateDirectory(_configsFolderPath);
            }

            // 监听规则状态变化，自动恢复不再满足条件的工作流
            RulesetService.StatusUpdated += RulesetServiceOnStatusUpdated;
        }

        private void RulesetServiceOnStatusUpdated(object sender, EventArgs e)
        {
            if (!IsAutomationEnabled) return;

            foreach (var workflow in Workflows.Where(x => x.ActionSet.IsOn && x.ActionSet.IsRevertEnabled))
            {
                if (RulesetService.IsRulesetSatisfied(workflow.Ruleset))
                    continue;
                ActionService.Revert(workflow.ActionSet);
            }
        }

        private string _currentConfig = "default";
        public string CurrentConfig
        {
            get => _currentConfig;
            set
            {
                if (value == _currentConfig) return;
                _currentConfig = value;
                OnPropertyChanged();
            }
        }

        public string CurrentConfigPath => Path.GetFullPath(Path.Combine(_configsFolderPath, CurrentConfig + ".json"));

        private ObservableCollection<Workflow> _workflows = new();
        public ObservableCollection<Workflow> Workflows
        {
            get => _workflows;
            set
            {
                if (Equals(value, _workflows)) return;
                _workflows = value;
                OnPropertyChanged();
            }
        }

        private List<string> _configs = new();
        public List<string> Configs
        {
            get => _configs;
            set
            {
                if (Equals(value, _configs)) return;
                _configs = value;
                OnPropertyChanged();
            }
        }

        private bool _isAutomationEnabled = true;
        public bool IsAutomationEnabled
        {
            get => _isAutomationEnabled;
            set
            {
                if (value == _isAutomationEnabled) return;
                _isAutomationEnabled = value;
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// 刷新配置文件列表
        /// </summary>
        public void RefreshConfigs()
        {
            Configs = Directory.GetFiles(_configsFolderPath, "*.json")
                               .Select(Path.GetFileNameWithoutExtension)
                               .Where(x => x != null)
                               .Select(x => x!)
                               .ToList();
        }

        /// <summary>
        /// 加载当前配置
        /// </summary>
        public void LoadConfig()
        {
            // 卸载当前工作流
            foreach (var workflow in Workflows)
            {
                UnloadWorkflow(workflow);
            }
            Workflows.CollectionChanged -= WorkflowsOnCollectionChanged;

            if (File.Exists(CurrentConfigPath))
            {
                try
                {
                    var json = File.ReadAllText(CurrentConfigPath);
                    Workflows = JsonConvert.DeserializeObject<ObservableCollection<Workflow>>(json) ?? new ObservableCollection<Workflow>();
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[Automation] 读取并反序列化配置失败，已回退为空工作流列表: {ex.Message}", LogHelper.LogType.Info);
                    Workflows = new ObservableCollection<Workflow>();
                }
            }
            else
            {
                Workflows = new ObservableCollection<Workflow>();
                SaveConfig();
            }

            foreach (var workflow in Workflows)
            {
                LoadWorkflow(workflow);
            }
            Workflows.CollectionChanged += WorkflowsOnCollectionChanged;
            LogHelper.WriteLogToFile(
                $"[Automation] 配置已加载: {CurrentConfig}, 工作流 {Workflows.Count} 个",
                LogHelper.LogType.Info);
        }

        /// <summary>
        /// 保存当前配置
        /// </summary>
        public void SaveConfig(string note = "")
        {
            try
            {
                var json = JsonConvert.SerializeObject(Workflows, Formatting.Indented);
                File.WriteAllText(CurrentConfigPath, json);
            }
            catch (Exception ex)
            {
                // 忽略保存失败
                LogHelper.WriteLogToFile($"[Automation] 配置保存失败 [{note}]: {ex.Message}", LogHelper.LogType.Warning);
            }
        }

        private void WorkflowsOnCollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            switch (e.Action)
            {
                case NotifyCollectionChangedAction.Add:
                    foreach (Workflow workflow in e.NewItems!)
                        LoadWorkflow(workflow);
                    break;
                case NotifyCollectionChangedAction.Remove:
                    foreach (Workflow workflow in e.OldItems!)
                        UnloadWorkflow(workflow);
                    break;
            }
            SaveConfig("CollectionChanged");
        }

        private void LoadWorkflow(Workflow workflow)
        {
            // 如果规则组为空，初始化一个默认的
            if (workflow.Ruleset.Groups.Count == 0)
            {
                workflow.Ruleset.Groups.Add(new RuleGroup
                {
                    Rules = new ObservableCollection<Rule> { new Rule() }
                });
            }

            void TriggersOnCollectionChanged(object s, NotifyCollectionChangedEventArgs e)
            {
                switch (e.Action)
                {
                    case NotifyCollectionChangedAction.Add:
                        foreach (TriggerSettings trigger in e.NewItems!)
                            LoadTrigger(workflow, trigger);
                        break;
                    case NotifyCollectionChangedAction.Remove:
                        foreach (TriggerSettings trigger in e.OldItems!)
                            UnloadTrigger(workflow, trigger);
                        break;
                }
            }

            workflow.Triggers.CollectionChanged += TriggersOnCollectionChanged;
            workflow.Unloading += OnWorkflowUnloading;

            foreach (var trigger in workflow.Triggers)
            {
                LoadTrigger(workflow, trigger);
            }

            return;

            void OnWorkflowUnloading(object sender, EventArgs e)
            {
                workflow.Unloading -= OnWorkflowUnloading;
                workflow.Triggers.CollectionChanged -= TriggersOnCollectionChanged;
            }
        }

        public void UnloadWorkflow(Workflow workflow)
        {
            workflow.Unload();
            foreach (var trigger in workflow.Triggers)
            {
                UnloadTrigger(workflow, trigger);
            }
        }

        private RulesetService _rulesetService;
        public RulesetService RulesetService =>
            _rulesetService ??= (_serviceProvider?.GetService(typeof(IRulesetService)) as RulesetService) ?? new RulesetService();

        private ActionService _actionService;
        public ActionService ActionService =>
            _actionService ??= (_serviceProvider?.GetService(typeof(IActionService)) as ActionService) ?? new ActionService();

        public void Dispose()
        {
            if (_rulesetService != null)
            {
                _rulesetService.StatusUpdated -= RulesetServiceOnStatusUpdated;
            }
        }

        private void LoadTrigger(Workflow workflow, TriggerSettings trigger)
        {
            if (trigger.TriggerInstance != null) return;

            // 通过 DI 容器解析触发器实例
            TriggerBase triggerInstance = null;
            if (_serviceProvider != null)
            {
                triggerInstance = AutomationRegistry.ResolveTrigger(_serviceProvider, trigger.Id);
            }

            if (triggerInstance == null) return;

            // 处理设置反序列化
            var settings = trigger.Settings;
            var triggerInfo = trigger.AssociatedTriggerInfo;
            if (triggerInfo?.SettingsType != null)
            {
                var settingsReal = settings ?? Activator.CreateInstance(triggerInfo.SettingsType);
                try
                {
                    if (settingsReal is JToken jToken)
                    {
                        settingsReal = jToken.ToObject(triggerInfo.SettingsType);
                    }
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[Automation] 加载触发器 \"{trigger.Id}\" 的设置反序列化失败，已回退为默认设置: {ex.Message}", LogHelper.LogType.Info);
                    settingsReal = Activator.CreateInstance(triggerInfo.SettingsType);
                }

                if (settingsReal?.GetType() != triggerInfo.SettingsType)
                {
                    settingsReal = Activator.CreateInstance(triggerInfo.SettingsType);
                }

                settings = settingsReal;
                trigger.Settings = settings;
            }

            triggerInstance.SettingsInternal = settings;
            triggerInstance.AssociatedWorkflow = workflow;
            triggerInstance.Triggered += TriggerTriggered;
            triggerInstance.TriggeredRecover += TriggerTriggeredRecover;
            trigger.TriggerInstance = triggerInstance;

            trigger.PropertyChanged += TriggerOnPropertyChanged;
            trigger.Unloading += TriggerOnUnloading;

            try
            {
                triggerInstance.Loaded();
            }
            catch (Exception ex)
            {
                // 触发器加载失败不影响其他
                LogHelper.WriteLogToFile($"[Automation] 加载触发器 \"{trigger.Id}\" 的 Loaded() 失败，该触发器不生效: {ex.Message}", LogHelper.LogType.Info);
            }

            return;

            void TriggerOnPropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (e.PropertyName != nameof(trigger.Id)) return;
                UnloadTrigger(workflow, trigger);
                LoadTrigger(workflow, trigger);
            }

            void TriggerOnUnloading(object sender, EventArgs e)
            {
                trigger.Unloading -= TriggerOnUnloading;
                trigger.PropertyChanged -= TriggerOnPropertyChanged;
            }
        }

        private void UnloadTrigger(Workflow workflow, TriggerSettings trigger)
        {
            if (trigger.TriggerInstance == null) return;

            trigger.Unload();

            try
            {
                trigger.TriggerInstance.UnLoaded();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Automation] 卸载触发器 \"{trigger.Id}\" 的 UnLoaded() 失败: {ex.Message}", LogHelper.LogType.Info);
            }

            trigger.TriggerInstance.Triggered -= TriggerTriggered;
            trigger.TriggerInstance.TriggeredRecover -= TriggerTriggeredRecover;
            trigger.TriggerInstance = null;
        }

        private void TriggerTriggered(object sender, EventArgs e)
        {
            if (!IsAutomationEnabled) return;
            if (sender is not TriggerBase trigger) return;

            var workflow = trigger.AssociatedWorkflow;
            if (workflow == null) return;
            if (!workflow.ActionSet.IsEnabled) return;

            if (workflow.ActionSet.IsRevertEnabled && workflow.ActionSet.IsOn) return;

            // 当启用自动恢复时，始终检查条件——自动恢复依赖条件判断来决定何时恢复，
            // 没有条件检查的自动恢复是无意义的
            if (workflow.IsConditionEnabled || workflow.ActionSet.IsRevertEnabled)
            {
                if (!RulesetService.IsRulesetSatisfied(workflow.Ruleset)) return;
            }

            ActionService.Invoke(workflow.ActionSet);
            LogHelper.WriteLogToFile(
                $"[Automation] 触发器已执行工作流: 触发器 {workflow.Triggers?.Count ?? 0} 个, 动作 {workflow.ActionSet?.Actions?.Count ?? 0} 个",
                LogHelper.LogType.Info);
            SaveConfig("TriggerTriggered");
        }

        private void TriggerTriggeredRecover(object sender, EventArgs e)
        {
            if (!IsAutomationEnabled) return;
            if (sender is not TriggerBase trigger) return;

            var workflow = trigger.AssociatedWorkflow;
            if (workflow == null) return;

            // 未启用恢复时，忽略触发器的恢复事件
            if (!workflow.ActionSet.IsRevertEnabled) return;
            if (!workflow.ActionSet.IsOn) return;

            ActionService.Revert(workflow.ActionSet);
            SaveConfig("TriggerTriggeredRecover");
        }
    }
}
