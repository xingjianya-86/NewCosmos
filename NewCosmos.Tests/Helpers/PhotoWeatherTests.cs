using NewCosmos.Constants;
using NewCosmos.Helpers;
using Xunit;

namespace NewCosmos.Tests.Helpers;

/// <summary>水印天气（2026-12 三改）：日期窗口选择、Open-Meteo 响应解析与 WMO 代码中文化。</summary>
public class PhotoWeatherTests
{
    private static readonly DateTime Today = new(2026, 12, 8);

    [Fact]
    public void BuildDailyUrl_近90天与未来15天_走预报接口()
    {
        var past = PhotoWeatherHelper.BuildDailyUrl(44.892901, 130.022539, new DateTime(2026, 11, 15), Today);
        var today = PhotoWeatherHelper.BuildDailyUrl(44.892901, 130.022539, Today, Today);
        var future = PhotoWeatherHelper.BuildDailyUrl(44.892901, 130.022539, Today.AddDays(15), Today);

        Assert.NotNull(past);
        Assert.NotNull(today);
        Assert.NotNull(future);
        Assert.StartsWith(PhotoWatermarkConstants.WeatherForecastApiUrl, past);

        var decoded = Uri.UnescapeDataString(past!);
        Assert.Contains("latitude=44.8929", decoded);
        Assert.Contains("longitude=130.0225", decoded);
        Assert.Contains("start_date=2026-11-15", decoded);
        Assert.Contains("end_date=2026-11-15", decoded);
        Assert.Contains("timezone=Asia/Shanghai", decoded);
    }

    [Fact]
    public void BuildDailyUrl_超出90天_走历史接口()
    {
        var url = PhotoWeatherHelper.BuildDailyUrl(44.89, 130.02, new DateTime(2025, 6, 1), Today);

        Assert.NotNull(url);
        Assert.StartsWith(PhotoWatermarkConstants.WeatherArchiveApiUrl, url);
    }

    [Fact]
    public void BuildDailyUrl_未来16天以外_无可靠预报返回空()
    {
        var url = PhotoWeatherHelper.BuildDailyUrl(44.89, 130.02, Today.AddDays(16), Today);

        Assert.Null(url);
    }

    [Fact]
    public void ParseDailyResponse_按日期取当天天气()
    {
        const string json = """
            {"daily":{
              "time":["2026-11-15","2026-11-16"],
              "weather_code":[71,3],
              "temperature_2m_max":[1.3,-2.0],
              "temperature_2m_min":[-4.8,-9.1]
            }}
            """;

        var daily = PhotoWeatherHelper.ParseDailyResponse(json, new DateTime(2026, 11, 16));

        Assert.NotNull(daily);
        Assert.Equal(3, daily!.Value.Code);
        Assert.Equal(-9.1, daily.Value.MinCelsius, 3);
        Assert.Equal(-2.0, daily.Value.MaxCelsius, 3);
    }

    [Fact]
    public void ParseDailyResponse_无数据或坏输入_返回空不抛()
    {
        Assert.Null(PhotoWeatherHelper.ParseDailyResponse(null, Today));
        Assert.Null(PhotoWeatherHelper.ParseDailyResponse("", Today));
        Assert.Null(PhotoWeatherHelper.ParseDailyResponse("{}", Today));
        Assert.Null(PhotoWeatherHelper.ParseDailyResponse("not-json", Today));
        Assert.Null(PhotoWeatherHelper.ParseDailyResponse("""{"daily":{"time":[]}}""", Today));
        Assert.Null(PhotoWeatherHelper.ParseDailyResponse(
            """{"daily":{"time":["2026-12-08"],"weather_code":[3],"temperature_2m_max":[null],"temperature_2m_min":[-2]}}""",
            Today));
        Assert.Null(PhotoWeatherHelper.ParseDailyResponse(
            """{"reason":"Parameter 'start_date' is out of allowed range"}""", Today));
    }

    [Theory]
    [InlineData(0, "晴")]
    [InlineData(2, "多云")]
    [InlineData(3, "阴")]
    [InlineData(61, "小雨")]
    [InlineData(75, "大雪")]
    [InlineData(95, "雷阵雨")]
    public void DescribeWeatherCode_Wmo中文映射(int code, string expected)
    {
        Assert.Equal(expected, PhotoWeatherHelper.DescribeWeatherCode(code));
    }

    [Fact]
    public void FormatLine_温度区间与相同温度()
    {
        Assert.Equal("天气：多云 2~10℃", PhotoWeatherHelper.FormatLine(new WeatherDaily(2, 2.2, 10.4)));
        Assert.Equal("天气：晴 5℃", PhotoWeatherHelper.FormatLine(new WeatherDaily(0, 5, 5)));
    }
}
