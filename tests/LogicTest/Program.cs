using System.Text.Json;
using AppLock;

namespace LogicTest;

internal static class Program
{
    private static int _failed;

    private static void Check(bool condition, string name)
    {
        if (condition) Console.WriteLine("  PASS  " + name);
        else
        {
            _failed++;
            Console.WriteLine("  FAIL  " + name);
        }
    }

    private static int Main()
    {
        Console.WriteLine("== Secrets / PBKDF2 ==");
        var h = Secrets.Hash("p@ssw0rd测试", 210000);
        Check(Secrets.Verify("p@ssw0rd测试", h.Salt, h.Hash, 210000), "正确密码校验通过");
        Check(!Secrets.Verify("p@ssw0rd", h.Salt, h.Hash, 210000), "错误密码校验失败");
        Check(!Secrets.Verify("p@ssw0rd测试", h.Salt, "", 210000), "空哈希视为失败");
        var h2 = Secrets.Hash("p@ssw0rd测试", 210000);
        Check(h2.Hash != h.Hash, "相同密码不同盐 -> 不同哈希");
        Check(!Secrets.Verify("p@ssw0rd测试", h2.Salt, h.Hash, 210000), "跨盐校验失败");

        Console.WriteLine("== AppConfig 密码/密保 ==");
        var cfg = new AppConfig { Iterations = 210000 };
        cfg.SetPassword("1234abcd");
        Check(cfg.AuthMode == "custom" && cfg.HasCredential, "设置密码后进入 custom 模式");
        Check(cfg.Check("1234abcd"), "自定义密码正确");
        Check(!cfg.Check("1234abc"), "自定义密码错误");

        cfg.SetAnswers("我的第一只宠物叫什么？", "  小 White  ", "我最喜欢的颜色是什么？", "蓝色");
        Check(cfg.HasRecovery, "密保已设置");
        Check(cfg.CheckAnswers("小 white", "蓝色"), "密保答案去空格+不区分大小写");
        Check(!cfg.CheckAnswers("小 white", "红色"), "错误密保答案拒绝");
        Check(!cfg.CheckAnswers("", ""), "空答案拒绝");

        Console.WriteLine("== JSON 持久化 ==");
        var json = JsonSerializer.Serialize(cfg, new JsonSerializerOptions { WriteIndented = true });
        var back = JsonSerializer.Deserialize<AppConfig>(json)!;
        Check(back.Check("1234abcd"), "反序列化后密码仍可校验");
        Check(back.CheckAnswers("小 white", "蓝色"), "反序列化后密保仍可校验");
        Check(back.PwdHash == cfg.PwdHash && back.Q1Hash == cfg.Q1Hash, "哈希字段完整保留");

        var clone = cfg.Clone();
        clone.SetPassword("另一把密码");
        Check(cfg.Check("1234abcd") && !cfg.Check("另一把密码"), "Clone 不影响原对象");

        Console.WriteLine("== 规则模型 ==");
        var calc = LockRule.FromAumid("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", "计算器");
        Check(calc.Kind == "uwp" && calc.Family == "Microsoft.WindowsCalculator_8wekyb3d8bbwe", "UWP 家族名解析");

        var notepad = LockRule.FromExe(@"C:\Windows\System32\notepad.exe");
        Check(notepad.ExeName == "notepad.exe" && notepad.Display == "notepad", "EXE 规则解析");
        Check(notepad.Key == "exe:notepad.exe", "EXE 规则 Key");

        var set = new RuleSet(new[] { calc, notepad });
        var w1 = new WindowInfo { ExeName = "notepad.exe", Ok = true };
        Check(set.Match(w1)?.Key == "exe:notepad.exe", "按 exe 名命中");
        var w2 = new WindowInfo { Aumid = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", Family = calc.Family, Ok = true };
        Check(set.Match(w2)?.Key == calc.Key, "按 AUMID 命中");
        var w3 = new WindowInfo { Aumid = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!SecondaryView", Family = calc.Family, Ok = true };
        Check(set.Match(w3)?.Key == calc.Key, "同包不同 AppId 也命中");
        var w4 = new WindowInfo { ExeName = "chrome.exe", Ok = true };
        Check(set.Match(w4) == null, "未锁定程序不命中");
        var w5 = new WindowInfo { ExeName = "apply.exe", Ok = true };
        Check(set.Match(w5) == null, "相似名不误命中");

        Console.WriteLine("== 系统进程保护 ==");
        Check(Exclusions.RejectReason("explorer.exe") != null, "explorer.exe 禁止锁定");
        Check(Exclusions.RejectReason("winlogon.exe") != null, "winlogon.exe 禁止锁定");
        Check(Exclusions.RejectReason("lockapp.exe") != null, "锁屏进程禁止锁定");
        Check(Exclusions.RejectReason("notepad.exe") == null, "notepad.exe 允许锁定");
        Check(Exclusions.IsHostProcess("applicationframehost.exe"), "共享宿主进程不杀");

        Console.WriteLine(_failed == 0 ? "\nALL TESTS PASSED" : $"\n{_failed} TEST(S) FAILED");
        return _failed == 0 ? 0 : 1;
    }
}
