using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCvSharp;
using Sdcb.PaddleInference;
using Sdcb.PaddleOCR;
using Sdcb.PaddleOCR.Models;

namespace Epic_Games_Account_Switcher_GameSync
{
    public sealed class OcrReader : IDisposable
    {
        private const int MaxWidth = 1920;
        private readonly PaddleOcrAll _ocr;
        private readonly object _gate = new object();

        public OcrReader(string modelsFolder = null)
        {
            var dir = modelsFolder ?? Path.Combine(AppContext.BaseDirectory, "Models");
            var model = new FullOcrModel(
                DetectionModel.FromDirectory(Path.Combine(dir, "det"), ModelVersion.V5),
                RecognizationModel.FromDirectoryV5(Path.Combine(dir, "rec")));
            _ocr = new PaddleOcrAll(model, PaddleDevice.Mkldnn(cpuMathThreadCount: 2)) { AllowRotateDetection = false, Enable180Classification = false };
        }

        public List<OcrBox> Read(GameFrame frame)
        {
            if (frame == null) return new List<OcrBox>();
            using (var bgra = Mat.FromPixelData(frame.Height, frame.Width, MatType.CV_8UC4, frame.Bgra))
            using (var bgr = bgra.CvtColor(ColorConversionCodes.BGRA2BGR))
            {
                var scale = frame.Width > MaxWidth ? (double)MaxWidth / frame.Width : 1.0;
                using (var input = scale < 1.0 ? bgr.Resize(new Size(0, 0), scale, scale, InterpolationFlags.Area) : bgr.Clone())
                {
                    PaddleOcrResult result;
                    lock (_gate) result = _ocr.Run(input);
                    return result.Regions.Select(r =>
                    {
                        var rect = r.Rect.BoundingRect();
                        return new OcrBox(r.Text,
                            frame.ScreenLeft + r.Rect.Center.X / scale,
                            frame.ScreenTop + r.Rect.Center.Y / scale,
                            rect.Width / scale, rect.Height / scale, r.Score);
                    }).ToList();
                }
            }
        }

        public void Dispose() { lock (_gate) _ocr.Dispose(); }
    }
}
