namespace LittleLedger.Core.Accounting;

public enum ChartTemplate
{
    /// <summary>公司／商號</summary>
    Company,

    /// <summary>自由工作者（執行業務、個人）</summary>
    Freelancer,
}

public sealed record TemplateAccount(
    string Code, string Name, AccountCategory Category, string? ParentCode, bool IsPostable, Side NormalSide) : IAccountInfo
{
    public bool IsActive => true;
}

/// <summary>
/// Default charts of accounts. Groups use the 3-digit codes of 經濟部「商業會計項目表」;
/// detail accounts add one digit. The code version is still to be confirmed by the product
/// owner (docs/00-decisions.md 未定案), so the lists live here as plain text: indentation
/// gives the hierarchy, a trailing " C" or " D" marks a contra account whose normal side
/// differs from its category, and accounts with children are headers (not postable).
/// Top-level lines give the category.
/// </summary>
public static class ChartTemplates
{
    private static readonly Dictionary<string, AccountCategory> Roots = new()
    {
        ["1"] = AccountCategory.Asset,
        ["2"] = AccountCategory.Liability,
        ["3"] = AccountCategory.Equity,
        ["4"] = AccountCategory.Revenue,
        ["5"] = AccountCategory.Expense,
        ["6"] = AccountCategory.Expense,
        ["71"] = AccountCategory.Revenue,
        ["75"] = AccountCategory.Expense,
        ["81"] = AccountCategory.Expense,
    };

    public static IReadOnlyList<TemplateAccount> Get(ChartTemplate template) => template switch
    {
        ChartTemplate.Company => Parse(CompanyText),
        ChartTemplate.Freelancer => Parse(FreelancerText),
        _ => throw new ArgumentOutOfRangeException(nameof(template)),
    };

    public static string DisplayName(ChartTemplate template) => template switch
    {
        ChartTemplate.Company => "公司／商號",
        ChartTemplate.Freelancer => "自由工作者",
        _ => template.ToString(),
    };

    internal static IReadOnlyList<TemplateAccount> Parse(string text)
    {
        var lines = text.Split('\n')
            .Select(l => l.TrimEnd('\r'))
            .Where(l => l.Trim().Length > 0)
            .Select(l =>
            {
                var depth = (l.Length - l.TrimStart(' ').Length) / 2;
                var parts = l.Trim().Split(' ');
                var contra = parts.Length == 3 ? parts[2] : null;
                return (Depth: depth, Code: parts[0], Name: parts[1], Contra: contra);
            })
            .ToList();

        var result = new List<TemplateAccount>(lines.Count);
        var stack = new List<(string Code, AccountCategory Category)>();
        for (var i = 0; i < lines.Count; i++)
        {
            var (depth, code, name, contra) = lines[i];
            if (depth > stack.Count) throw new FormatException($"Line '{code}' is indented too far.");
            stack.RemoveRange(depth, stack.Count - depth);
            var category = depth == 0
                ? Roots.TryGetValue(code, out var c) ? c : throw new FormatException($"Unknown root '{code}'.")
                : stack[^1].Category;
            var hasChildren = i + 1 < lines.Count && lines[i + 1].Depth > depth;
            var side = contra switch
            {
                null => AccountRules.NormalSideFor(category),
                "C" => Side.Credit,
                "D" => Side.Debit,
                _ => throw new FormatException($"Unknown marker '{contra}' on '{code}'."),
            };
            result.Add(new TemplateAccount(code, name, category, depth == 0 ? null : stack[^1].Code, !hasChildren, side));
            stack.Add((code, category));
        }
        return result;
    }

    private const string CompanyText = """
        1 資產
          111 現金及約當現金
            1111 現金
            1112 零用金
            1113 銀行存款
            1116 約當現金
          112 短期投資
            1121 短期投資
          113 應收票據
            1131 應收票據
            1139 備抵呆帳－應收票據 C
          114 應收帳款
            1141 應收帳款
            1142 應收帳款－信用卡
            1149 備抵呆帳－應收帳款 C
          118 其他應收款
            1181 其他應收款
            1182 應收收益
            1183 應收退稅款
          121 存貨
            1211 商品存貨
            1212 原料
            1213 在製品
            1214 製成品
            1215 物料
          125 預付費用
            1251 預付租金
            1252 預付保險費
            1258 其他預付費用
          126 預付款項
            1261 預付貨款
            1268 其他預付款項
          128 其他流動資產
            1281 進項稅額
            1282 留抵稅額
            1283 暫付款
            1284 代付款
            1285 員工借支
            1286 預付稅款
          132 長期投資
            1321 長期股權投資
          141 土地
            1411 土地
          143 房屋及建物
            1431 房屋及建物
            1439 累計折舊－房屋及建物 C
          144 機器設備
            1441 機器設備
            1449 累計折舊－機器設備 C
          145 運輸設備
            1451 運輸設備
            1459 累計折舊－運輸設備 C
          146 辦公設備
            1461 辦公設備
            1469 累計折舊－辦公設備 C
          152 租賃權益改良
            1521 租賃權益改良
            1529 累計折舊－租賃權益改良 C
          158 雜項設備
            1581 雜項設備
            1589 累計折舊－雜項設備 C
          175 電腦軟體
            1751 電腦軟體
          178 其他無形資產
            1781 其他無形資產
          186 存出保證金
            1861 存出保證金
          188 雜項資產
            1881 雜項資產
        2 負債
          211 短期借款
            2111 銀行透支
            2112 銀行借款
            2118 其他短期借款
          213 應付票據
            2131 應付票據
          214 應付帳款
            2141 應付帳款
            2142 應付帳款－信用卡
          216 應付所得稅
            2161 應付所得稅
          217 應付費用
            2171 應付薪資
            2172 應付租金
            2173 應付利息
            2174 應付營業稅
            2175 應付勞健保費
            2176 應付退休金
            2178 其他應付費用
          218 其他應付款
            2181 應付設備款
            2182 銷項稅額
            2183 代收款
            2184 代扣所得稅
            2185 代扣二代健保補充保費
            2188 其他應付款
          226 預收款項
            2261 預收貨款
            2262 預收收入
          228 其他流動負債
            2281 暫收款
            2282 業主往來
          232 長期借款
            2321 長期銀行借款
          286 存入保證金
            2861 存入保證金
        3 權益
          311 資本
            3111 資本（股本）
          321 資本公積
            3211 資本公積
          331 法定盈餘公積
            3311 法定盈餘公積
          332 特別盈餘公積
            3321 特別盈餘公積
          335 未分配盈餘
            3351 累積盈虧
            3353 本期損益
          351 庫藏股
            3511 庫藏股票 D
        4 營業收入
          411 銷貨收入
            4111 銷貨收入
          417 銷貨退回
            4171 銷貨退回 D
          419 銷貨折讓
            4191 銷貨折讓 D
          461 勞務收入
            4611 勞務收入
          471 業務收入
            4711 業務收入
          488 其他營業收入
            4881 其他營業收入
        5 營業成本
          511 銷貨成本
            5111 銷貨成本
          512 進貨
            5121 進貨
            5122 進貨費用
            5123 進貨退出 C
            5124 進貨折讓 C
          561 勞務成本
            5611 勞務成本
          588 其他營業成本
            5881 其他營業成本
        6 營業費用
          62 管理及總務費用
            6251 薪資支出
            6252 租金支出
            6253 文具用品
            6254 旅費
            6255 運費
            6256 郵電費
            6257 修繕費
            6258 廣告費
            6259 水電瓦斯費
            6261 保險費
            6262 交際費
            6263 捐贈
            6264 稅捐
            6265 呆帳損失
            6266 折舊
            6267 各項攤提
            6268 伙食費
            6269 職工福利
            6271 研究發展費
            6272 佣金支出
            6273 訓練費
            6274 勞務費
            6275 書報雜誌
            6276 勞健保費
            6277 退休金
            6278 銀行手續費
            6288 其他費用
        71 營業外收益
          7111 利息收入
          7121 投資收益
          7131 兌換利益
          7151 處分資產利益
          7481 其他收入
        75 營業外費損
          7511 利息費用
          7521 投資損失
          7531 兌換損失
          7551 處分資產損失
          7881 其他損失
        81 所得稅
          8111 所得稅費用
        """;

    private const string FreelancerText = """
        1 資產
          111 現金及約當現金
            1111 現金
            1113 銀行存款
          114 應收帳款
            1141 應收帳款
            1142 應收帳款－信用卡
          118 其他應收款
            1181 其他應收款
          125 預付費用
            1258 預付費用
          128 其他流動資產
            1281 進項稅額
            1283 暫付款
            1286 預付稅款
          146 辦公設備
            1461 辦公設備
            1469 累計折舊－辦公設備 C
          175 電腦軟體
            1751 電腦軟體
          186 存出保證金
            1861 存出保證金
        2 負債
          214 應付帳款
            2141 應付帳款
            2142 應付帳款－信用卡
          217 應付費用
            2178 應付費用
          218 其他應付款
            2182 銷項稅額
            2184 代扣所得稅
            2185 代扣二代健保補充保費
            2188 其他應付款
          226 預收款項
            2262 預收收入
          228 其他流動負債
            2282 業主往來
        3 權益
          311 資本
            3111 業主資本
          335 未分配盈餘
            3351 累積盈虧
            3353 本期損益
        4 營業收入
          411 銷貨收入
            4111 銷貨收入
          461 勞務收入
            4611 勞務收入
          471 業務收入
            4711 執行業務收入
        5 營業成本
          512 進貨
            5121 進貨
          561 勞務成本
            5611 勞務成本
        6 營業費用
          62 管理及總務費用
            6251 薪資支出
            6252 租金支出
            6253 文具用品
            6254 旅費
            6255 運費
            6256 郵電費
            6257 修繕費
            6258 廣告費
            6259 水電瓦斯費
            6261 保險費
            6262 交際費
            6264 稅捐
            6266 折舊
            6274 勞務費
            6275 書報雜誌
            6276 勞健保費
            6278 銀行手續費
            6288 其他費用
        71 營業外收益
          7111 利息收入
          7481 其他收入
        75 營業外費損
          7511 利息費用
          7881 其他損失
        """;
}
