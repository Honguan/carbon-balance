using System.Globalization;
using System.Net;

namespace CarbonFootprint.Web.Services;

/// <summary>Readable pages for browser requests that end in an empty error response; other clients keep the bare status code.</summary>
public static class StatusPages
{
    public static async Task WriteAsync(HttpContext context)
    {
        if (context.Response.HasStarted || !context.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase)) return;

        var (title, message) = Describe(context.Response.StatusCode, context.Response.Headers.RetryAfter);
        context.Response.ContentType = "text/html; charset=utf-8";
        await context.Response.WriteAsync($"""
            <!DOCTYPE html>
            <html lang="zh-Hant-TW">
            <head>
                <meta charset="utf-8" />
                <meta name="viewport" content="width=device-width, initial-scale=1.0" />
                <link rel="icon" type="image/svg+xml" href="/favicon.svg" />
                <title>{title} - 碳衡產品碳足跡系統</title>
                <link rel="stylesheet" href="/lib/bootstrap/dist/css/bootstrap.min.css" />
                <link rel="stylesheet" href="/css/site.css" />
            </head>
            <body>
                <main class="container py-5" id="main-content">
                    <h1>{title}</h1>
                    <p>{message}</p>
                    <p><a class="btn btn-success" href="/">回到首頁</a></p>
                    <p class="workspace-help">如需協助，請提供代碼 <code>{WebUtility.HtmlEncode(context.TraceIdentifier)}</code></p>
                </main>
            </body>
            </html>
            """, context.RequestAborted);
    }

    private static (string Title, string Message) Describe(int statusCode, string? retryAfter) => statusCode switch
    {
        StatusCodes.Status400BadRequest => ("無法處理這次送出", "頁面可能已過期或資料不完整。請返回上一頁、重新整理後再送出。"),
        StatusCodes.Status403Forbidden => ("沒有權限", "你的帳號不能執行這項操作。請聯絡組織的管理者。"),
        StatusCodes.Status404NotFound => ("找不到這個頁面", "網址可能有誤，資料可能已移除，或你目前的組織沒有這筆資料。"),
        StatusCodes.Status413PayloadTooLarge => ("檔案太大", "上傳的檔案超過系統上限。請縮小檔案後再試。"),
        StatusCodes.Status429TooManyRequests => ("操作太頻繁", int.TryParse(retryAfter, CultureInfo.InvariantCulture, out var seconds)
            ? $"為了保護帳號，系統暫時停止接受這項操作。請約 {Math.Max(1, (seconds + 59) / 60)} 分鐘後再試。"
            : "為了保護帳號，系統暫時停止接受這項操作。請稍後再試。"),
        _ => ("暫時無法完成", "這次操作沒有完成。請稍後再試；若持續發生，請聯絡系統管理者。")
    };
}
