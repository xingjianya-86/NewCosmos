using System.Collections;
using Microsoft.Maui.Controls;
using NewCosmos.Models.Entities;

namespace NewCosmos.Converters;

/// <summary>
/// 高龄停发搜索结果模板选择器：同一 CollectionView 混排「当前库」与「导入库」两类条目。
/// 按条目类型选当前库 / 导入库模板，按条目在 ItemsSource 中的索引奇偶选交替行色模板，
/// 避免两个搜索结果列表叠放导致上层空列表拦截点击。
/// 用法：设置 CurrentEven/OddTemplate、ImportedEven/OddTemplate 四个 DataTemplate。
/// </summary>
public class ElderlyStopSearchTemplateSelector : DataTemplateSelector
{
    public DataTemplate CurrentEvenTemplate { get; set; } = null!;

    public DataTemplate CurrentOddTemplate { get; set; } = null!;

    public DataTemplate ImportedEvenTemplate { get; set; } = null!;

    public DataTemplate ImportedOddTemplate { get; set; } = null!;

    protected override DataTemplate OnSelectTemplate(object item, BindableObject container)
    {
        var isOdd = false;
        if (container is CollectionView cv && cv.ItemsSource is IList list)
        {
            var index = list.IndexOf(item);
            isOdd = index >= 0 && index % 2 == 1;
        }

        if (item is ElderlyImportedSearchItem)
            return isOdd ? ImportedOddTemplate : ImportedEvenTemplate;

        return isOdd ? CurrentOddTemplate : CurrentEvenTemplate;
    }
}
