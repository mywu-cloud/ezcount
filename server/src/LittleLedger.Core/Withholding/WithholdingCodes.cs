using System.Text.RegularExpressions;

namespace LittleLedger.Core.Withholding;

public sealed record CodeName(string Code, string Name);

/// <summary>
/// Code tables of the 綜合所得稅資料電子申報作業要點 (docs/specs/withholding-u8-114.md): 稽徵機關代號 (附件 2),
/// 執行業務業別 (附件 3), 稿費必要費用別 (附件 3 之 1), 其他所得給付項目 (附件 3 之 2), and the rule for
/// 第 11 欄 of each income format.
/// </summary>
public static partial class WithholdingCodes
{
    public static readonly IReadOnlyList<CodeName> TaxOffices = Parse("""
        A03 臺北國稅局信義分局|A04 臺北國稅局北投稽徵所|A07 臺北國稅局大同稽徵所|A08 臺北國稅局中北稽徵所|A09 臺北國稅局萬華稽徵所|
        A10 臺北國稅局中正分局|A11 臺北國稅局松山分局|A12 臺北國稅局南港稽徵所|A13 臺北國稅局文山稽徵所|A14 臺北國稅局大安分局|
        A15 臺北國稅局中南稽徵所|A16 臺北國稅局士林稽徵所|A72 臺北國稅局內湖稽徵所|
        E02 高雄國稅局新興稽徵所|E03 高雄國稅局鹽埕稽徵所|E04 高雄國稅局苓雅稽徵所|E06 高雄國稅局鼓山稽徵所|E07 高雄國稅局楠梓稽徵所|
        E08 高雄國稅局前鎮稽徵所|E10 高雄國稅局三民分局|E11 高雄國稅局小港稽徵所|E12 高雄國稅局左營稽徵所|E83 高雄國稅局鳳山分局|
        E84 高雄國稅局旗山稽徵所|E85 高雄國稅局岡山稽徵所|
        C01 北區國稅局基隆分局|C03 北區國稅局信義稽徵所（基隆）|F30 北區國稅局板橋分局|F31 北區國稅局三重稽徵所|F32 北區國稅局淡水稽徵所|
        F33 北區國稅局新店稽徵所|F34 北區國稅局瑞芳服務處|F28 北區國稅局汐止稽徵所|F35 北區國稅局中和稽徵所|F36 北區國稅局新莊稽徵所|
        G36 北區國稅局宜蘭分局|G37 北區國稅局羅東稽徵所|H39 北區國稅局桃園分局|H38 北區國稅局楊梅稽徵所|H40 北區國稅局中壢稽徵所|
        H41 北區國稅局大溪稽徵所|H42 北區國稅局蘆竹稽徵所|J42 北區國稅局竹北分局|J43 北區國稅局竹東稽徵所|O44 北區國稅局新竹分局|
        U96 北區國稅局花蓮分局|U97 北區國稅局玉里稽徵所|W01 北區國稅局金門稽徵所|Z01 北區國稅局馬祖服務處|
        B47 中區國稅局東山稽徵所|B48 中區國稅局民權稽徵所|B49 中區國稅局臺中分局|B58 中區國稅局大智稽徵所|B50 中區國稅局豐原分局|
        B51 中區國稅局沙鹿稽徵所|B52 中區國稅局大屯稽徵所|B53 中區國稅局東勢稽徵所|K45 中區國稅局苗栗分局|K46 中區國稅局竹南稽徵所|
        M59 中區國稅局南投分局|M60 中區國稅局埔里稽徵所|M61 中區國稅局竹山稽徵所|N55 中區國稅局彰化分局|N56 中區國稅局員林稽徵所|
        N57 中區國稅局北斗稽徵所|P63 中區國稅局雲林分局|P64 中區國稅局北港稽徵所|P65 中區國稅局虎尾稽徵所|
        D70 南區國稅局臺南分局|D71 南區國稅局安南稽徵所|D73 南區國稅局新營分局|D74 南區國稅局新化稽徵所|D75 南區國稅局佳里稽徵所|
        I66 南區國稅局嘉義市分局|Q67 南區國稅局嘉義縣分局|Q68 南區國稅局民雄稽徵所|T90 南區國稅局屏東分局|T91 南區國稅局東港稽徵所|
        T92 南區國稅局潮州稽徵所|T93 南區國稅局恆春稽徵所|V94 南區國稅局臺東分局|X99 南區國稅局澎湖分局
        """);

    /// <summary>附件 3 執行業務者業別代號 (9A). Codes 10–97 not listed here are accepted but shown without a name.</summary>
    public static readonly IReadOnlyList<CodeName> ProfessionalKinds = Parse("""
        10 律師|11 會計師|12 精算師|13 地政士|14 記帳士|15 仲裁人|16 民間公證人|17 不動產估價師|18 代辦國有非公用財產租賃等|
        19 記帳及報稅代理人|20 技師|21 建築師|22 公共安全檢查人員|23 未具資格代辦商業登記等|24 工匠（工資）|25 工匠（工料）|26 引水人|
        27 律師（法律扶助、公設辯護）|28 工藝師（工資）|29 工藝師（工料）|30 內科醫師|31 外科醫師|32 小兒科醫師|33 婦產科醫師|34 眼科醫師|
        35 耳鼻喉科醫師|36 牙醫師|37 精神科醫師|38 骨科醫師|39 其他科別醫師|40 助產師（士）|41 藥師|42 醫事檢驗師（生）|45 營養師|
        46 報准支援之醫師|47 獸醫師|48 皮膚科醫師|49 家醫科醫師|50 中醫師|51 語言治療師|52 人壽保險醫療檢查|53 物理治療師|54 職能治療師|
        55 心理師|56 牙體技術師（生）|57 政府政策補助弱勢服務|58 自費疫苗注射|59 健保 C 肝用藥|61 書畫家、版畫家|62 命理卜卦|70 表演人|
        71 保險經紀人|72 節目製作人|73 公益彩券立即型經銷商|76 一般經紀人|90 其他|91 商標代理人|92 程式設計師|93 專利師及專利代理人|
        94 無律師資格之訴訟代理人|95 無建築師資格之設計監造|96 無地政士資格之土地登記|97 代辦大陸人民事務
        """);

    /// <summary>附件 3 之 1 稿費必要費用別 (9B).</summary>
    public static readonly IReadOnlyList<CodeName> RoyaltyKinds = Parse("98 非自行出版（稿費、版稅、講演鐘點費等）|99 自行出版");

    /// <summary>附件 3 之 2 其他所得給付項目代號 (92).</summary>
    public static readonly IReadOnlyList<CodeName> OtherIncomeKinds = Parse("""
        80 私立駕訓班|81 文理補習班|82 技藝補習班|84 私立托兒所及幼兒園|86 兒童課後照顧中心|87 私立護理之家及養護機構|
        88 立案之私立護理及長照等機構|8A 職工福利金|8B 違約金|8C 三七五租約終止補償|8D 非自有房地遷讓補償|8E 多層次傳銷直購獎金或補助|
        8F 技術費|8Z 其他
        """);

    public static bool IsTaxOffice(string? code) => code is not null && TaxOffices.Any(o => o.Code == code);

    /// <summary>
    /// Checks 第 11 欄 for the income type: required code for 9A/9B/92/51, optional ≤ 12 letters or digits otherwise.
    /// Returns null when valid, else a message telling the user how to fix it.
    /// </summary>
    public static string? CheckDetailCode(IncomeType type, string? code) => type switch
    {
        IncomeType.Professional => code is { Length: 2 } && code.All(char.IsAsciiDigit) && int.Parse(code) is >= 10 and <= 97
            ? null : "執行業務報酬要選業別代號，例如 11 會計師、90 其他。",
        IncomeType.Royalty => code is "98" or "99" ? null : "稿費、版稅要選必要費用別：98 非自行出版或 99 自行出版。",
        IncomeType.Other => code is not null && OtherIncomeKinds.Any(k => k.Code == code) ? null : "其他所得要選給付項目，例如 8B 違約金、8Z 其他。",
        IncomeType.Rent => code is not null && HouseTaxNo().IsMatch(code)
            ? null : "租金要填房屋稅籍編號 12 碼（第 1 碼英文字母、2～5 碼英文或數字、其餘為數字），可在房屋稅單上找到。",
        _ => code is null || (code.Length <= 12 && code.All(char.IsAsciiLetterOrDigit)) ? null : "所得人代號最多 12 個英文字母或數字。",
    };

    /// <summary>扣繳單位稅籍編號: 4 digits, a digit or F/G/H/P, 4 digits.</summary>
    public static bool IsUnitTaxRegNo(string? value) => value is not null && UnitTaxRegNo().IsMatch(value);

    [GeneratedRegex("^[A-Z][A-Z0-9]{4}[0-9]{7}$")]
    private static partial Regex HouseTaxNo();

    [GeneratedRegex("^[0-9]{4}[0-9FGHP][0-9]{4}$")]
    private static partial Regex UnitTaxRegNo();

    private static List<CodeName> Parse(string table) => table
        .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(e => e.Split(' ', 2))
        .Select(p => new CodeName(p[0], p[1]))
        .ToList();
}
