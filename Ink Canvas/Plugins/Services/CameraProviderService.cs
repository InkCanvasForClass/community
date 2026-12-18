using System;

namespace Ink_Canvas.Plugins
{
    /// <summary>
    /// <see cref="ICameraProviderService"/> 的宿主实现：把插件注册的虚拟摄像头交给
    /// <see cref="Ink_Canvas.Helpers.CameraProviderRegistry"/>。
    /// <para>注册表是单例，摄像头服务（<see cref="Ink_Canvas.Helpers.DirectShowCameraService"/>）
    /// 和视频展台 UI（MainWindow）都直接读取同一个实例，因此这里只做参数校验与转发。</para>
    /// </summary>
    internal sealed class CameraProviderService : ICameraProviderService
    {
        /// <inheritdoc/>
        public void RegisterProvider(IPluginCameraProvider provider)
        {
            try
            {
                if (provider == null) throw new ArgumentNullException(nameof(provider));

                // PluginManager uses manifest.Id as the unload cleanup key. Enforce the same
                // identity at registration so a provider cannot keep a collectible plugin ALC alive.
                string pluginId = PluginManager.Instance.CurrentLoadingPluginId;
                if (string.IsNullOrWhiteSpace(pluginId))
                    throw new InvalidOperationException("RegisterProvider 必须在插件 Initialize 阶段调用。");
                if (!string.Equals(provider.ProviderId, pluginId, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException(
                        $"ProviderId 必须与插件 manifest.Id 一致（当前插件：{pluginId}）。",
                        nameof(provider));

                Helpers.CameraProviderRegistry.Instance.Register(provider);
            }
            catch (Exception ex)
            {
                Helpers.LogHelper.WriteLogToFile(
                    $"[CameraProvider] RegisterProvider 失败: {ex.Message}",
                    Helpers.LogHelper.LogType.Error);
                throw;
            }
        }

        /// <inheritdoc/>
        public void UnregisterProvider(IPluginCameraProvider provider)
        {
            try
            {
                Helpers.CameraProviderRegistry.Instance.Unregister(provider);
            }
            catch (Exception ex)
            {
                Helpers.LogHelper.WriteLogToFile(
                    $"[CameraProvider] UnregisterProvider 失败: {ex.Message}",
                    Helpers.LogHelper.LogType.Error);
            }
        }

        /// <inheritdoc/>
        public void NotifyCamerasChanged(IPluginCameraProvider provider)
        {
            try
            {
                Helpers.CameraProviderRegistry.Instance.NotifyCamerasChanged(provider);
            }
            catch (Exception ex)
            {
                Helpers.LogHelper.WriteLogToFile(
                    $"[CameraProvider] NotifyCamerasChanged 失败: {ex.Message}",
                    Helpers.LogHelper.LogType.Error);
            }
        }
    }
}
