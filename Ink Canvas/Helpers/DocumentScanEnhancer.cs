using OpenCvSharp;
using OpenCvSharp.Extensions;
using System;
using System.Drawing;
using Size = OpenCvSharp.Size;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 高清晰度文档扫描增强引擎（希沃 EasiCamera 同款方案）。
    /// 核心亮点：
    /// 1. 单通道平滑照度场估计与统一亮度除法，配合大尺度椭圆形核，既去除顶灯光斑阴影又保护印刷灰色底纹；
    /// 2. 宏观低频空间白平衡（Lab 色度平面大尺度中值+高斯偏色场扣除），彻底消除镜头“两边偏绿、中间偏粉”等空间色偏，
    ///    使背景与文字边缘同步归回中性基准，从源头根除字迹边缘杂色与反向互补色光晕；
    /// 3. 全程连续单调的平滑色调曲线与无硬切亮区色度净化，彻底告别二值硬阈值+膨胀圆点掩膜，
    ///    印刷灰色底纹、半色调网点与阴影色块平滑均匀不碎裂，文字黑润清晰不断笔；
    /// 4. 高门槛连续色度增益与近中性色散收敛，黑灰字边缘清爽干净，红笔、蓝墨水鲜艳纯正；
    /// 5. 提供增效彩色（默认）、增效黑白、灰度模式三种情景滤镜，兼顾清晰度与保真度。
    /// </summary>
    internal static class DocumentScanEnhancer
    {
        private static readonly byte[] SmoothToneCurveLut = BuildSmoothToneCurveLut();
        private static readonly byte[] HighlightChromaRetentionLut = BuildHighlightChromaRetentionLut();
        /// <summary>
        /// 对输入位图应用文档扫描增强。
        /// </summary>
        /// <param name="srcBitmap">输入位图（未修改）。</param>
        /// <param name="mode">扫描方案模式（增效彩色 / 增效黑白 / 灰度模式）。</param>
        /// <returns>增强后的新位图；失败时返回 null。</returns>
        public static Bitmap Enhance(Bitmap srcBitmap, ScanColorMode mode)
        {
            if (srcBitmap == null) return null;

            try
            {
                using var src = BitmapConverter.ToMat(srcBitmap);
                if (src.Empty()) return null;

                using var enhanced = EnhanceMat(src, mode);
                if (enhanced == null || enhanced.Empty()) return null;

                return BitmapConverter.ToBitmap(enhanced);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[DocumentScan] 扫描增强异常: {ex.Message}", LogHelper.LogType.Warning);
                return null;
            }
        }

        /// <summary>
        /// 对 OpenCV Mat 进行核心扫描增强运算。
        /// </summary>
        public static Mat EnhanceMat(Mat src, ScanColorMode mode)
        {
            if (src == null || src.Empty()) return null;

            // 统一为 3 通道 BGR 格式处理
            Mat bgr = src;
            bool ownsBgr = false;
            if (src.Channels() == 4)
            {
                bgr = new Mat();
                Cv2.CvtColor(src, bgr, ColorConversionCodes.BGRA2BGR);
                ownsBgr = true;
            }
            else if (src.Channels() == 1)
            {
                bgr = new Mat();
                Cv2.CvtColor(src, bgr, ColorConversionCodes.GRAY2BGR);
                ownsBgr = true;
            }

            try
            {
                switch (mode)
                {
                    case ScanColorMode.EnhancedBlackWhite:
                        return ProcessEnhancedBlackWhite(bgr);
                    case ScanColorMode.Grayscale:
                        return ProcessGrayscale(bgr);
                    case ScanColorMode.EnhancedColor:
                    default:
                        return ProcessEnhancedColor(bgr);
                }
            }
            finally
            {
                if (ownsBgr) bgr.Dispose();
            }
        }

        /// <summary>
        /// 方案一：增效彩色（软件默认）。
        /// 具备宏观空间白平衡、连续灰阶保真与 Lab 亮度色度解耦的高保真彩色扫描滤镜：
        /// 1. 单通道照度除法统一归一化，消除顶灯光斑阴影，保护印刷灰块照度连续性；
        /// 2. CIE-Lab 空间解耦：对 a/b 色度平面做宏观低频空间白平衡，彻底消除镜头两边偏绿、中间偏粉的色偏与字迹边缘杂色；
        /// 3. 全程连续单调平滑色调曲线 + 连续亮区色度净化，杜绝二值膨胀掩膜导致的印刷灰色色块变模糊圆点；
        /// 4. 高门槛平滑色度增强与近中性色散收敛，搭配纯 L 通道温和微锐化，字迹清晰黑润、红蓝批注纯正干净。
        /// </summary>
        private static Mat ProcessEnhancedColor(Mat bgr)
        {
            // 1. 估计单通道背景照度场（提取纸张真实明度低频场）
            using var bgIlluminationSingle = EstimateIlluminationBackgroundSingleChannel(bgr);

            // 2. 通道除法统一归一化：BGR 三通道同时除以同一个背景明度标量场
            //    I_norm(c) = (I(c) / I_bg_single) * 255.0
            using var bgrFloat = new Mat();
            bgr.ConvertTo(bgrFloat, MatType.CV_32FC3);

            using var bg3Ch = new Mat();
            Cv2.CvtColor(bgIlluminationSingle, bg3Ch, ColorConversionCodes.GRAY2BGR);

            using var normFloat = new Mat();
            Cv2.Divide(bgrFloat, bg3Ch, normFloat, scale: 255.0);
            Cv2.Min(normFloat, new Scalar(255.0, 255.0, 255.0), normFloat);
            Cv2.Max(normFloat, new Scalar(0.0, 0.0, 0.0), normFloat);

            using var normalized = new Mat();
            normFloat.ConvertTo(normalized, MatType.CV_8UC3);

            // 3. 转入 CIE-Lab 色彩空间：实现明度（L）与色度（a, b）的完全解耦
            using var lab = new Mat();
            Cv2.CvtColor(normalized, lab, ColorConversionCodes.BGR2Lab);

            Mat[] labChannels = Cv2.Split(lab);
            using var lChan = labChannels[0]; // 亮度 L (0 ~ 255)
            using var aChan = labChannels[1]; // 绿-红色度 a (中性为 128)
            using var bChan = labChannels[2]; // 蓝-黄色度 b (中性为 128)

            // 4. 宏观低频空间白平衡（仅作用于 a, b 色度通道）：
            //    提取并扣除镜头/光源导致的慢变空间偏色场（如两边偏绿、中间偏粉），
            //    使纸张背景与黑灰字边缘同步归回中性基准，彻底消除文字边缘杂色且绝不产生反向彩边
            using var wbA = new Mat();
            using var wbB = new Mat();
            RemoveSpatialColorCast(aChan, bChan, wbA, wbB);

            // 5. 全程连续单调平滑色调映射（仅作用于 L 亮度通道）：
            //    纯白纸底平滑拉升至 255，深色字迹适度加深，中间灰阶（印刷灰色底纹/阴影色块）连续保真，
            //    彻底杜绝硬阈值二值化 + 膨胀羽化把印刷灰块撕裂成模糊圆点混合
            using var tonedL = new Mat();
            Cv2.LUT(lChan, SmoothToneCurveLut, tonedL);

            // 6. 连续亮区背景色度净化（无硬阈值、无膨胀圆点）：
            //    在接近纯白纸面的高亮区域平滑衰减微弱残留彩噪，保留印刷灰块与所有彩色字迹色度
            using var cleanA = new Mat();
            using var cleanB = new Mat();
            CleanBackgroundChromaSmoothly(tonedL, wbA, wbB, cleanA, cleanB);

            // 7. 高门槛平滑色度增强与近中性色散收敛（在 a, b 色度平面）：
            //    压制黑灰字边缘残留的极微弱传感器色散，仅对真正彩色批注（红笔、蓝笔等）做平滑增艳
            using var boostedA = new Mat();
            using var boostedB = new Mat();
            BoostChromaSmoothly(cleanA, cleanB, boostedA, boostedB);

            // 8. 细节反遮罩微锐化（仅作用于 L 亮度通道，色度通道 a/b 绝对不参与）：
            //    温和锐化提升文字清晰度，同时避免把印刷灰色色块的细微半色调网点过度放大
            using var blurredL = new Mat();
            Cv2.GaussianBlur(tonedL, blurredL, new Size(0, 0), sigmaX: 1.6);

            using var sharpLFloat = new Mat();
            using var toneLFloat = new Mat();
            using var blurLFloat = new Mat();
            tonedL.ConvertTo(toneLFloat, MatType.CV_32FC1);
            blurredL.ConvertTo(blurLFloat, MatType.CV_32FC1);

            // L_sharp = 1.18 * toneL - 0.18 * blurL
            Cv2.AddWeighted(toneLFloat, 1.18, blurLFloat, -0.18, 0, sharpLFloat);
            Cv2.Min(sharpLFloat, new Scalar(255.0), sharpLFloat);
            Cv2.Max(sharpLFloat, new Scalar(0.0), sharpLFloat);

            using var sharpL = new Mat();
            sharpLFloat.ConvertTo(sharpL, MatType.CV_8UC1);

            // 9. 合并增强后的 Lab 通道并转回 BGR
            using var finalLab = new Mat();
            Cv2.Merge(new[] { sharpL, boostedA, boostedB }, finalLab);

            var result = new Mat();
            Cv2.CvtColor(finalLab, result, ColorConversionCodes.Lab2BGR);
            return result;
        }

        /// <summary>
        /// 方案二：增效黑白。
        /// 试卷与答题卡专用，高对比度纯白底纯黑字，保留完整连笔笔画。
        /// </summary>
        private static Mat ProcessEnhancedBlackWhite(Mat bgr)
        {
            // 1. 基于字迹保护与去阴影后的高质量彩色图
            using var enhancedColor = ProcessEnhancedColor(bgr);

            // 2. 转灰度
            using var gray = new Mat();
            Cv2.CvtColor(enhancedColor, gray, ColorConversionCodes.BGR2GRAY);

            // 3. 自适应局部阈值二值化（动态块大小保护笔画）
            using var binary = new Mat();
            int blockSize = (int)Math.Round(Math.Max(gray.Width, gray.Height) / 70.0);
            if (blockSize % 2 == 0) blockSize += 1;
            if (blockSize < 17) blockSize = 17;

            Cv2.AdaptiveThreshold(gray, binary, 255,
                AdaptiveThresholdTypes.GaussianC, ThresholdTypes.Binary, blockSize, 8.0);

            // 4. 转回 3 通道返回
            var result = new Mat();
            Cv2.CvtColor(binary, result, ColorConversionCodes.GRAY2BGR);
            return result;
        }

        /// <summary>
        /// 方案三：灰度模式。
        /// 去色，消除纸张底色与杂色，保留复杂示意图的平滑灰阶层次。
        /// </summary>
        private static Mat ProcessGrayscale(Mat bgr)
        {
            // 1. 基于字迹保护与去阴影后的高质量彩色图
            using var enhancedColor = ProcessEnhancedColor(bgr);

            // 2. 转灰度
            using var gray = new Mat();
            Cv2.CvtColor(enhancedColor, gray, ColorConversionCodes.BGR2GRAY);

            // 3. 对比度自适应直方图均衡（CLAHE）：突出微弱文字同时保持整体柔和
            using var clahe = Cv2.CreateCLAHE(clipLimit: 2.0, tileGridSize: new Size(8, 8));
            using var claheResult = new Mat();
            clahe.Apply(gray, claheResult);

            // 4. 转回 3 通道返回
            var result = new Mat();
            Cv2.CvtColor(claheResult, result, ColorConversionCodes.GRAY2BGR);
            return result;
        }

        /// <summary>
        /// 构造全程单调平滑的文档色调映射 LUT（仅用于 CIE-Lab 的 L 亮度通道）：
        /// - 亮部 (>= 232)：平滑收敛至 255 纯白纸底；
        /// - 中间灰阶 (约 175 ~ 232)：平滑连续保真，确保印刷灰色色块/底纹与半色调网点均匀不碎裂；
        /// - 暗部 (&lt; 175)：平滑施加温和下压，使黑字、浅灰字迹黑润清晰，边缘抗锯齿自然无镂空。
        /// </summary>
        private static byte[] BuildSmoothToneCurveLut()
        {
            const double whiteCutoff = 232.0;
            byte[] lut = new byte[256];
            for (int i = 0; i < 256; i++)
            {
                double u = Math.Min(1.0, i / whiteCutoff);
                // 仅在暗部至中暗部（u < 0.78，对应 L < ~180）平滑施加深色下压，
                // 避免压暗印刷灰色底纹色块（通常 L 在 180 ~ 225 之间）
                double wDark = 1.0 - SmoothStep(0.45, 0.78, u);
                double y = u * (1.0 - 0.28 * wDark * (1.0 - u));

                int val = (int)Math.Round(y * 255.0);
                if (val < 0) val = 0;
                if (val > 255) val = 255;
                // 严格保证单调非递减
                if (i > 0 && val < lut[i - 1]) val = lut[i - 1];
                lut[i] = (byte)val;
            }
            return lut;
        }

        /// <summary>
        /// 构造高光白底色度保留权重 LUT（0 ~ 255 对应 0.0 ~ 1.0）：
        /// L &lt;= 215 时完整保留色度（保护所有彩色字迹与灰/彩底纹），
        /// L 在 215 ~ 245 之间平滑衰减，L >= 245 时归零为中性纯白。
        /// </summary>
        private static byte[] BuildHighlightChromaRetentionLut()
        {
            byte[] lut = new byte[256];
            for (int i = 0; i < 256; i++)
            {
                double retention = 1.0 - SmoothStep(215.0, 245.0, i);
                int val = (int)Math.Round(retention * 255.0);
                lut[i] = (byte)Math.Min(255, Math.Max(0, val));
            }
            return lut;
        }

        private static double SmoothStep(double edge0, double edge1, double x)
        {
            if (x <= edge0) return 0.0;
            if (x >= edge1) return 1.0;
            double t = (x - edge0) / (edge1 - edge0);
            return t * t * (3.0 - 2.0 * t);
        }

        /// <summary>
        /// 宏观低频空间白平衡（消除镜头色偏/Color Shading，如两边偏绿、中间偏粉）：
        /// 在极低分辨率下使用大核中值滤波剔除局部文字/印章，再经大核高斯模糊得到极度平滑的纸面偏色场，
        /// 全图统一扣除限幅后的宏观偏移量。由于偏色场像素级梯度近乎为 0，背景与文字边缘同步回到中性基准，
        /// 彻底消除文字边缘杂色且绝不产生反向互补色光晕。
        /// </summary>
        private static void RemoveSpatialColorCast(Mat aChan, Mat bChan, Mat outA, Mat outB)
        {
            RemoveSingleChannelSpatialColorCast(aChan, outA);
            RemoveSingleChannelSpatialColorCast(bChan, outB);
        }

        private static void RemoveSingleChannelSpatialColorCast(Mat ch, Mat output)
        {
            int w = ch.Width;
            int h = ch.Height;

            // 缩放到低分辨率（宽约 96px）仅提取宏观空间偏色场
            const int targetW = 96;
            double scale = (double)w / targetW;
            if (scale < 1.0) scale = 1.0;
            int sw = Math.Max(3, (int)Math.Round(w / scale));
            int sh = Math.Max(3, (int)Math.Round(h / scale));

            using var small = new Mat();
            Cv2.Resize(ch, small, new Size(sw, sh), 0, 0, InterpolationFlags.Area);

            // 大尺度中值滤波：彻底滤除红蓝字迹、细线条与普通印章，只留下纸张底色偏色
            int ksize = Math.Max(15, (int)Math.Round(sw / 4.0));
            int maxDim = Math.Min(sw, sh);
            if (ksize > maxDim) ksize = maxDim;
            if (ksize % 2 == 0) ksize = ksize > 1 ? ksize - 1 : 1;
            if (ksize < 3) ksize = 3;

            using var median = new Mat();
            Cv2.MedianBlur(small, median, ksize);

            // 大核高斯模糊：保证宏观偏色场极其顺滑，字迹轮廓两侧偏移一致
            using var smoothSmall = new Mat();
            Cv2.GaussianBlur(median, smoothSmall, new Size(0, 0), sigmaX: Math.Max(4.0, ksize * 0.4));

            using var fullBg8U = new Mat();
            Cv2.Resize(smoothSmall, fullBg8U, new Size(w, h), 0, 0, InterpolationFlags.Cubic);

            using var bgFloat = new Mat();
            fullBg8U.ConvertTo(bgFloat, MatType.CV_32FC1);

            // 计算宏观偏色偏移 offset = bg - 128，并限制最大补偿幅度 ±24（防止纯色彩纸被强行洗成灰色）
            using var offset = new Mat();
            Cv2.Subtract(bgFloat, new Scalar(128.0), offset);
            Cv2.Min(offset, new Scalar(24.0), offset);
            Cv2.Max(offset, new Scalar(-24.0), offset);

            using var origFloat = new Mat();
            ch.ConvertTo(origFloat, MatType.CV_32FC1);

            using var corrected = new Mat();
            Cv2.Subtract(origFloat, offset, corrected);
            Cv2.Min(corrected, new Scalar(255.0), corrected);
            Cv2.Max(corrected, new Scalar(0.0), corrected);

            corrected.ConvertTo(output, MatType.CV_8UC1);
        }

        /// <summary>
        /// 连续亮区背景色度净化（无硬阈值、无膨胀圆点）：
        /// 根据亮度平滑衰减接近纯白纸面的微弱残留彩噪，保留灰块与彩色字迹。
        /// </summary>
        private static void CleanBackgroundChromaSmoothly(Mat lChan, Mat aChan, Mat bChan, Mat outA, Mat outB)
        {
            using var retention8U = new Mat();
            Cv2.LUT(lChan, HighlightChromaRetentionLut, retention8U);

            using var retentionFloat = new Mat();
            retention8U.ConvertTo(retentionFloat, MatType.CV_32FC1, 1.0 / 255.0);

            AttenuateChromaChannel(aChan, retentionFloat, outA);
            AttenuateChromaChannel(bChan, retentionFloat, outB);
        }

        private static void AttenuateChromaChannel(Mat ch, Mat retentionFloat, Mat output)
        {
            using var chFloat = new Mat();
            ch.ConvertTo(chFloat, MatType.CV_32FC1);

            using var delta = new Mat();
            Cv2.Subtract(chFloat, new Scalar(128.0), delta);

            using var scaledDelta = new Mat();
            Cv2.Multiply(delta, retentionFloat, scaledDelta);

            using var finalFloat = new Mat();
            Cv2.Add(scaledDelta, new Scalar(128.0), finalFloat);
            Cv2.Min(finalFloat, new Scalar(255.0), finalFloat);
            Cv2.Max(finalFloat, new Scalar(0.0), finalFloat);

            finalFloat.ConvertTo(output, MatType.CV_8UC1);
        }

        /// <summary>
        /// 高门槛连续色度增益与近中性色散收敛（在 CIE-Lab 空间）：
        /// - 当 rho &lt;= 4.0（近中性黑/灰字边缘残留的极微弱传感器色散），平滑收敛（0.40 ~ 1.0），让字迹边缘彻底清爽；
        /// - 当 4.0 &lt; rho &lt;= 10.0，保持 1.0 原样保真，不放大淡灰底纹噪点；
        /// - 当 rho 在 10.0 ~ 24.0 时，平滑过渡到 1.32 倍增益，让红笔、蓝笔等真实彩色批注饱满纯正。
        /// </summary>
        private static void BoostChromaSmoothly(Mat aChan, Mat bChan, Mat outA, Mat outB)
        {
            using var aFloat = new Mat();
            using var bFloat = new Mat();
            aChan.ConvertTo(aFloat, MatType.CV_32FC1);
            bChan.ConvertTo(bFloat, MatType.CV_32FC1);

            // da = a - 128, db = b - 128
            using var da = new Mat();
            using var db = new Mat();
            Cv2.Subtract(aFloat, new Scalar(128.0), da);
            Cv2.Subtract(bFloat, new Scalar(128.0), db);

            // rho = sqrt(da^2 + db^2)
            using var daSq = new Mat();
            using var dbSq = new Mat();
            Cv2.Multiply(da, da, daSq);
            Cv2.Multiply(db, db, dbSq);

            using var rhoSq = new Mat();
            Cv2.Add(daSq, dbSq, rhoSq);

            using var rho = new Mat();
            Cv2.Sqrt(rhoSq, rho);

            // 1. 近中性色散收敛因子：lowFactor = 0.40 + 0.60 * clamp(rho / 4.0, 0, 1)
            using var lowT = new Mat();
            Cv2.Divide(rho, new Scalar(4.0), lowT);
            Cv2.Min(lowT, new Scalar(1.0), lowT);
            Cv2.Max(lowT, new Scalar(0.0), lowT);

            using var lowScaled = new Mat();
            Cv2.Multiply(lowT, new Scalar(0.60), lowScaled);

            using var lowFactor = new Mat();
            Cv2.Add(lowScaled, new Scalar(0.40), lowFactor);

            // 2. 高门槛彩色增益因子：highBoost = 1.0 + 0.32 * clamp((rho - 10.0) / 14.0, 0, 1)
            using var rhoMinus = new Mat();
            Cv2.Subtract(rho, new Scalar(10.0), rhoMinus);
            Cv2.Max(rhoMinus, new Scalar(0.0), rhoMinus);

            using var highT = new Mat();
            Cv2.Divide(rhoMinus, new Scalar(14.0), highT);
            Cv2.Min(highT, new Scalar(1.0), highT);

            using var extraGain = new Mat();
            Cv2.Multiply(highT, new Scalar(0.32), extraGain);

            using var highBoost = new Mat();
            Cv2.Add(extraGain, new Scalar(1.0), highBoost);

            // 3. 合成连续增益：gain = lowFactor * highBoost
            using var gain = new Mat();
            Cv2.Multiply(lowFactor, highBoost, gain);

            using var boostedDa = new Mat();
            using var boostedDb = new Mat();
            Cv2.Multiply(da, gain, boostedDa);
            Cv2.Multiply(db, gain, boostedDb);

            using var finalAFloat = new Mat();
            using var finalBFloat = new Mat();
            Cv2.Add(boostedDa, new Scalar(128.0), finalAFloat);
            Cv2.Add(boostedDb, new Scalar(128.0), finalBFloat);
            Cv2.Min(finalAFloat, new Scalar(255.0), finalAFloat);
            Cv2.Max(finalAFloat, new Scalar(0.0), finalAFloat);
            Cv2.Min(finalBFloat, new Scalar(255.0), finalBFloat);
            Cv2.Max(finalBFloat, new Scalar(0.0), finalBFloat);

            finalAFloat.ConvertTo(outA, MatType.CV_8UC1);
            finalBFloat.ConvertTo(outB, MatType.CV_8UC1);
        }

        /// <summary>
        /// 单通道平滑背景照度场估计：
        /// 取三通道最大值（最亮白底表征），通过较大尺度椭圆形形态学闭运算抹去笔迹与中等宽度灰底框，
        /// 再经大核高斯滤波和双三次插值还原为极其平滑的照度场（CV_32FC1，取值 1.0 ~ 255.0）。
        /// 统一用于三通道除法，消除顶灯光斑阴影同时避免印刷灰块内部产生局部照度起伏。
        /// </summary>
        private static Mat EstimateIlluminationBackgroundSingleChannel(Mat bgr)
        {
            int ow = bgr.Width;
            int oh = bgr.Height;

            int targetW = 600;
            double scale = (double)ow / targetW;
            if (scale < 1.0) scale = 1.0;
            int scaledW = Math.Max(1, (int)Math.Round(ow / scale));
            int scaledH = Math.Max(1, (int)Math.Round(oh / scale));

            using var small = new Mat();
            Cv2.Resize(bgr, small, new Size(scaledW, scaledH), 0, 0, InterpolationFlags.Area);

            // 取 B、G、R 三通道最大值作为未受彩色笔迹压暗的基底亮度
            Mat[] channels = Cv2.Split(small);
            using var maxBG = new Mat();
            Cv2.Max(channels[0], channels[1], maxBG);
            using var baseLum = new Mat();
            Cv2.Max(maxBG, channels[2], baseLum);
            foreach (var ch in channels) ch.Dispose();

            // 较大尺度椭圆形形态学闭运算（Close）：抹去黑色字迹、彩色笔迹并跨过常见印刷灰底块，
            // 同时避免矩形核在灰块边界留下十字/方形阶跃痕迹
            int ksize = Math.Max(25, (int)Math.Round(scaledW / 14.0));
            int maxDim = Math.Min(scaledW, scaledH);
            if (ksize > maxDim) ksize = maxDim;
            if (ksize % 2 == 0) ksize = ksize > 1 ? ksize - 1 : 1;
            if (ksize < 3) ksize = 3;
            using var kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(ksize, ksize));

            using var closed = new Mat();
            Cv2.MorphologyEx(baseLum, closed, MorphTypes.Close, kernel);

            // 大核高斯模糊抚平闭运算可能残留的微小过渡阶跃
            using var blurred = new Mat();
            Cv2.GaussianBlur(closed, blurred, new Size(0, 0), sigmaX: Math.Max(3.0, ksize * 0.35));

            // 双三次插值放回原图尺寸，并转为浮点型单通道
            using var fullBg8U = new Mat();
            Cv2.Resize(blurred, fullBg8U, new Size(ow, oh), 0, 0, InterpolationFlags.Cubic);

            var fullBgFloat = new Mat();
            fullBg8U.ConvertTo(fullBgFloat, MatType.CV_32FC1);
            Cv2.Max(fullBgFloat, new Scalar(1.0), fullBgFloat); // 防止除以 0
            return fullBgFloat;
        }
    }
}
