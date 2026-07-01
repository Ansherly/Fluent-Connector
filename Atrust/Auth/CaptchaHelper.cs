using System.Collections.Generic;
using System.Text.Json;

namespace FluentConnector.Atrust.Auth;

/// <summary>
/// 图形验证码坐标处理工具。
/// 将用户点击坐标构建为服务端期望的 JSON 格式。
/// 参考 Go 源码 client/atrust/auth/graph_check_code.go。
/// </summary>
public static class CaptchaHelper
{
    /// <summary>
    /// 构建图形验证码 JSON 字符串。
    /// </summary>
    /// <param name="clickPoints">用户点击坐标列表 (x, y)。</param>
    /// <param name="imageWidth">原始图片宽度。</param>
    /// <param name="imageHeight">原始图片高度。</param>
    /// <returns>JSON 字符串，如 {"coordinates":[[x1,y1],[x2,y2]],"width":400,"height":200}。</returns>
    public static string BuildCaptchaJson(List<(int X, int Y)> clickPoints, int imageWidth, int imageHeight)
    {
        var coordinates = new List<List<int>>();
        foreach (var pt in clickPoints)
        {
            coordinates.Add(new List<int> { pt.X, pt.Y });
        }

        var result = new Dictionary<string, object>
        {
            ["coordinates"] = coordinates,
            ["width"] = imageWidth,
            ["height"] = imageHeight
        };

        return JsonSerializer.Serialize(result);
    }
}
