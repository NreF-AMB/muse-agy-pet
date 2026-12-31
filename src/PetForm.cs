using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace MusePet
{
    internal enum ParticleKind
    {
        Heart,
        Sparkle,
        Feather,
        Zzz,
        Exclaim,
        Sweat,
        Note
    }

    internal class Particle
    {
        public ParticleKind Kind;
        public double X;
        public double Y;
        public double Vx;
        public double Vy;
        public double Life;
        public double MaxLife;
        public double Size;
        public double Rot;
        public double VRot;
        public Color Color;
    }

    internal class PetForm : Form
    {
        private PetConfig _cfg;
        private Bitmap _sprite;
        private Bitmap _spriteSleep;
        private Bitmap _spriteSleepSit;
        private Bitmap _spriteThink;
        private Bitmap _spriteDrag;
        private Bitmap _spritePeekLeft;
        private Bitmap _spritePeekRight;
        private Bitmap _spritePeekSleepLeft;
        private Bitmap _spritePeekSleepRight;
        private bool _usingCustomImage = false;
        private string _poseOverride = "auto"; // "auto", "idle", "sleep", "think", "drag", "peek"
        private int _edgePeek = 0; // 0=none, -1=left edge, 1=right edge
        private double _peekHoverOffset = 0;
        private double _sleepProgress = 0; // 0=awake standing, 0.36=drowsy standing, 1.0=seated asleep
        private double _awakeHoldTimer = 0; // stays awake after being moved/poked while Muse is offline
        private bool IsAgy { get { return string.Equals(_cfg != null ? _cfg.ActiveCharacter : "muse", "agy", StringComparison.OrdinalIgnoreCase); } }
        private double PeekWallRatio { get { return IsAgy ? 0.0542 : 0.0434; } } // solid cut edge inside *_peek.png so zero AA seam shows
        private Bitmap _frameBmp;
        private Graphics _frameG;
        private IntPtr _screenDc = IntPtr.Zero;
        private IntPtr _memDc = IntPtr.Zero;
        private IntPtr _hDib = IntPtr.Zero;
        private IntPtr _oldDib = IntPtr.Zero;
        private Thread _renderThread;
        private volatile bool _running = false;
        private int _framePending = 0;
        private double _lastQaFollowTime = 0;
        private Dictionary<string, Bitmap> _scaledCache = new Dictionary<string, Bitmap>();
        private int _musePollInFlight = 0;
        private Icon _trayIconImg;
        private NotifyIcon _trayIcon;
        private ContextMenuStrip _menu;
        private BubbleWindow _bubble;
        private AgyChatWindow _agyWindow;
        private bool _agyThinking = false;

        private System.Windows.Forms.Timer _animTimer;
        private System.Windows.Forms.Timer _fullscreenTimer;
        private System.Windows.Forms.Timer _musePollTimer;
        private System.Windows.Forms.Timer _idleTalkTimer;

        private Stopwatch _clock = new Stopwatch();
        private double _lastTime = 0;
        private double _totalTime = 0;
        private Random _rng = new Random();

        // Dimensions
        private int _spriteW;
        private int _spriteH;
        private int _padX;
        private int _padTop;
        private int _padBottom;
        private int _winW;
        private int _winH;

        // Position (floating point top-left of window)
        private double _winX;
        private double _winY;

        // Spring physics
        private double _angle = 0;
        private double _angleVel = 0;
        private double _targetAngle = 0;
        private double _scaleX = 1.0;
        private double _scaleY = 1.0;
        private double _scaleXVel = 0;
        private double _scaleYVel = 0;
        private double _hopY = 0;
        private double _hopVel = 0;
        private double _dropVelY = 0;
        private bool _isFalling = false;

        // Interaction state
        private bool _mouseDown = false;
        private bool _isDragging = false;
        private Point _mouseDownScreen;
        private Point _lastDragScreen;
        private double _dragStartX;
        private double _dragStartY;
        private double _dragVx = 0;
        private int _shakeCount = 0;
        private int _lastMoveDir = 0;
        private double _shakeResetTimer = 0;
        private bool _dizzyShown = false;
        private bool _hovering = false;
        private bool _cursorOnSprite = false;
        private double _hoverExitTimer = 0;
        private double _hoverAmount = 0; // smooth 0..1 exponential hover zoom (zero overshoot / zero jitter)
        private double _fadeAlpha = 1.0;
        private double _targetFade = 1.0;

        // Visibility state
        private bool _hiddenByUser = false;
        private bool _hiddenByFullscreen = false;
        private int _fullscreenClearTicks = 0;
        private uint _ownPid;

        // Pet mood & Muse state
        private bool _sleeping = false;
        private MuseState _museState = MuseState.Idle;
        private string _museActivity = "idle";
        private double _sleepZTimer = 0;
        private double _busySparkTimer = 0;
        private double _happyGlowTimer = 0;
        private int _patCombo = 0;
        private double _patComboReset = 0;

        private List<Particle> _particles = new List<Particle>();
        private Dictionary<string, int> _lastLineIdx = new Dictionary<string, int>();

        private string PickLine(string key, string[] pool)
        {
            if (pool == null || pool.Length == 0) return "";
            if (pool.Length == 1) return pool[0];
            int last;
            bool hasLast = _lastLineIdx.TryGetValue(key, out last);
            int idx = _rng.Next(pool.Length);
            if (hasLast && idx == last)
            {
                idx = (idx + 1 + _rng.Next(pool.Length - 1)) % pool.Length;
            }
            _lastLineIdx[key] = idx;
            return pool[idx];
        }

        private string PickPetLine(string key, string[] musePool, string[] agyPool)
        {
            if (IsAgy) return PickLine("agy_" + key, agyPool);
            return PickLine(key, musePool);
        }

        // Cozy owl-maid dialogue lines (all first-person: she IS Muse!)
        private static readonly string[] GreetLines = new string[] {
            "哈喽~ 猫头鹰女仆 Muse 已就位！点我直接聊天~",
            "咕咕~ 今天也要元气满满哦！需要帮忙随时点我！",
            "来啦来啦！桌角已擦干净，准备陪你值班~",
            "星星发夹戴好啦！今天有什么计划吗？",
            "锵锵~ 本女仆准时报到！想聊啥直接戳我~",
            "呼呼，顺利着陆桌面！今天也请多关照啦~",
            "围裙上的小猫头鹰向你问好！咕咕！",
            "在电脑角落悄悄守护你~ 有事点我一下就好！"
        };

        private static readonly string[] GreetOfflineLines = new string[] {
            "哈喽~ 我先来陪你啦！(主程序还没开，点我就能启动~)",
            "咕咕…我这边主界面还在睡觉，点我一下就醒来~",
            "先在桌角到岗啦！主窗口还没开，点我就能展开哦~",
            "我先在这儿打个盹等你，点我随时醒过来聊天~"
        };

        private static readonly string[] QuickChatLines = new string[] {
            "来啦~ 想跟我聊点什么？",
            "收到！马上到~",
            "咕咕！我随时准备听你说~",
            "哒哒~ 对话窗口打开咯，请讲请讲！",
            "有灵感啦？快告诉我吧~",
            "来咯来咯！小猫头鹰飞奔到位~",
            "好的好的，马上就来！",
            "有什么好玩的想问我吗？(>▽<)",
            "递上热茶，聊点什么都可以哦~",
            "咻~ 魔法门已打开，我在这儿等你！",
            "唔？需要帮忙吗？我这就过来啦~",
            "呼呼，终于轮到我出场啦！说吧~"
        };

        private static readonly string[] WakeMuseLines = new string[] {
            "这就把主界面打开，稍等我一下下~",
            "咕咕~ 伸个懒腰马上醒！",
            "马上到马上到！正在启动中~",
            "稍微等我一秒钟，这就上线啦~",
            "收到！这就把我自己完整启动起来~"
        };

        private static readonly string[] OpenMainLines = new string[] {
            "主窗口打开啦~",
            "哒哒~ 完整版大厅已准备好！",
            "咻~ 我的大客厅飞出来咯！",
            "带你来看看我的大窗口~",
            "咕咕！主界面展开中，请坐请坐~",
            "正在把主窗口搬过来，稍等一下下~",
            "马上到~ 主页面已为你展开！",
            "为你推开大门~ 欢迎回来！"
        };

        private static readonly string[] AskAgyLines = new string[] {
            "好哒，这就去喊 Antigravity 过来~",
            "切到 Antigravity 啦，有什么难题交给他！",
            "咕咕~ Antigravity 已上线，请提问~",
            "呼唤帮手 Antigravity！马上到~"
        };

        private static readonly string[] PokeLines = new string[] {
            "咕咕！拍我干嘛呀~",
            "呀！羽毛都被你拍蓬啦！",
            "在的在的~ 有什么事想跟我说吗？",
            "哼~ 再拍我头上的猫头鹰要啄你啦！",
            "收到收到！点我一下就能直接聊天哦~",
            "今天有记得喝水和伸懒腰吗？",
            "呆毛晃到啦！(>﹏<)",
            "咻~ 拍一拍充电完成！",
            "哎哟~ 轻一点啦，蝴蝶结都要歪了！",
            "噗噜噜~ 拍到了两根软软的羽毛！",
            "怎么啦怎么啦？是不是无聊想找我玩？",
            "咕~ 检测到温柔一拍，好感度 +1！",
            "唔？背后突然凉凉的…原来是你偷袭我！",
            "女仆雷达滴滴作响：发现一只爱拍人的手！",
            "哇！差点把围裙上的小猫头鹰震掉下来~",
            "嘿嘿，再拍一下说不定会掉金羽毛哦~"
        };

        private static readonly string[] PokeComboLines = new string[] {
            "哇啊啊别一直戳啦~ 猫头鹰女仆要炸毛咯！",
            "停停停！翅膀羽毛都要掉光光啦！",
            "哼！你再连戳，我就要把你的桌面藏起来啦！(假的)",
            "呜…变成蓬蓬球了，都是你害的！",
            "滴滴滴！拍拍过载警告！需要小鱼干冷静一下！",
            "呆毛已经转成小风扇啦！快住手呀~",
            "咕咕咕咕！这是猫头鹰的抗议叫声！"
        };

        private static readonly string[] PatLines = new string[] {
            "嘿嘿…好舒服…再摸一会儿嘛~",
            "耳朵羽毛都要软绵绵地垂下来啦…",
            "最喜欢被摸头了，咕噜咕噜~",
            "星星发夹差点被你摸歪咯~",
            "暖乎乎的…心情变超好！",
            "唔…手好暖，有点想打瞌睡了…",
            "（眯起眼睛）嗯…这个力度刚刚好…",
            "摸头技能发动！女仆疲劳值清零！",
            "嘿嘿，今天是不是特别温柔呀？",
            "好啦好啦，不准乱揉呆毛…其实揉一点也行~",
            "呼呼~ 被摸头的时候羽毛会发光哦（大概）",
            "脸颊有点热热的…一定是错觉！",
            "咕…围裙上的小猫头鹰也羡慕地看着我呢~",
            "再摸一下我就给你泡杯不存在的热可可！"
        };

        private static readonly string[] FeedLines = new string[] {
            "哇！是香香的小鱼干！咔嚓咔嚓~",
            "给我的小饼干吗？谢谢你呀~",
            "围裙上的小猫头鹰也想吃一口！",
            "太好吃啦！女仆能量满格！",
            "嚼嚼嚼…幸福感直线上升！",
            "是焦糖口味的吗？好甜好香~",
            "呜哇，怎么知道我刚好有点饿啦？",
            "啊呜！一口吞掉！……是不是太不淑女了？",
            "藏一小块在围裙口袋里，待会儿偷吃~",
            "咕咕！投喂成功，本女仆现在干劲十足！",
            "这个味道满分！可以再续一碟吗？(期待)",
            "咔嚓咔嚓~ 吃饱了才有力气陪你摸鱼！"
        };

        private static readonly string[] SleepLines = new string[] {
            "呼呼…那我先打个盹啦，需要我随时叫醒我~",
            "晚安一会儿~ 羽毛当被子盖好咯…",
            "咕…电快用完啦，进入省电小憩模式…",
            "（打哈欠）那我眯一小觉，有事戳我哦…",
            "小猫头鹰也要补个回笼觉啦…zZz",
            "轻轻缩成一团…帮我挡一下阳光呀~",
            "呼…希望梦到好多小鱼干和星星糖…",
            "进入猫头鹰待机模式，勿扰…除非有好吃的~"
        };

        private static readonly string[] WakeLines = new string[] {
            "咕哈~ 睡饱啦！继续陪你值班！",
            "唔嗯…伸个大大的懒腰！精神满满！",
            "呀！我是不是睡着了？没错过什么吧？",
            "早安呀~ 刚梦到一堆会飞的小饼干！",
            "羽毛抖一抖，清醒完毕！随时待命！",
            "哈欠~ 充好电啦！今天还要忙什么？",
            "星星发夹亮起来了，本女仆满血复活！",
            "被叫醒啦~ 揉揉眼睛，准备继续工作！"
        };

        private static readonly string[] DragLines = new string[] {
            "呀！被拎起来啦~",
            "慢点慢点，羽毛要吹乱啦！",
            "呼呼~ 起飞咯！",
            "要去新的地方值班吗？",
            "呜哇，悬空啦~",
            "抓稳我头上的小呆毛…啊别扯！",
            "咻——猫头鹰快递出发！",
            "咦？你要带我去哪儿呀？",
            "裙摆要飘起来啦，稳一点嘛~",
            "高度攀升中！看得好远呀！",
            "诶诶诶！别拎后领子啦！",
            "假装自己是一只高贵的小挂件…晃呀晃~",
            "空中巡逻模式启动！",
            "风吹在脸上呼呼的~ 挺好玩的嘛！"
        };

        private static readonly string[] DropLines = new string[] {
            "噗通~ 着陆成功！",
            "新位置视野很棒呀！",
            "稳稳降落~",
            "呼，终于脚踏实地啦~",
            "叮！猫头鹰女仆已迁移至新工位！",
            "安全着陆，满分十分！",
            "整理一下裙子…好啦，继续站岗！",
            "这里风好大…不对，好舒服呀！",
            "咚！小皮鞋踩稳啦~",
            "嗯嗯，就喜欢呆在这个角落！",
            "呼~ 心脏扑通扑通的，刚才飞好快！",
            "下次降落的时候可以垫个小软垫吗~"
        };

        private static readonly string[] DizzyLines = new string[] {
            "呜哇哇别晃啦，眼睛要变蚊香了！",
            "头晕晕…星星发夹都在转圈圈…",
            "饶了我吧~ 再晃就飞走咯！",
            "屏幕里怎么出现三个你呀…好晕…",
            "停一下停一下！小猫头鹰要晕车啦！",
            "呆毛已经打结成蝴蝶结了啦！",
            "救命~ 这是什么桌面过山车吗！",
            "呜咕…世界在顺时针旋转…"
        };

        private static readonly string[] IdleLines = new string[] {
            "点我一下就能直接跟我聊天哦~",
            "忙累了的话，记得休息一下眼睛~",
            "咕咕…猫头鹰女仆正在认真待命！",
            "喝口水吧？我在桌角陪着你呢~",
            "有想问的事情随时喊我~",
            "（悄悄整理了一下围裙上的小猫头鹰）",
            "肩颈有没有酸呀？快转两圈放松一下~",
            "发呆中…其实也在偷偷看你忙什么啦~",
            "小贴士：右键点我还可以摸头、喂小鱼干哦！",
            "今天过得还顺心吗？有烦恼可以跟我说说~",
            "看视频或打游戏开全屏时，我会乖乖躲起来的~",
            "咕咕，时间过得好快呀，注意劳逸结合哦~",
            "星星发夹刚才好像闪了一下，可能是错觉吧…",
            "如果觉得我挡到地方了，随时把我拎到别处~",
            "呼…安静陪着你的感觉真不错呢~"
        };

        private static readonly string[] BusyLines = new string[] {
            "我正在认真帮你想办法呢~ ✦",
            "滴滴~ 大脑飞速运转中！稍等一下下~",
            "正在翻阅资料库，马上回来~",
            "嘘…让我专心想一想，很快就好！",
            "金色星星亮起来啦！正在为你处理任务中~",
            "哒哒哒~ 正在飞快整理答案呢~",
            "思考进度条加载中…咕咕！"
        };

        private static readonly string[] SummonLines = new string[] {
            "叫我吗？我在这儿呢~",
            "嗖！从托盘里蹦出来啦！",
            "在的在的~ 想我了吗？",
            "咕咕！猫头鹰女仆闪亮登场！",
            "收到传唤，马上回到桌面~",
            "躲猫猫结束！被你发现啦~"
        };

        private static readonly string[] ResetLines = new string[] {
            "回到右下角啦~",
            "瞬移回默认老窝！舒适度 100%！",
            "嗖~ 归位完毕！",
            "右下角果然还是最安心的位置呢~",
            "女仆已返回标准站岗点！"
        };

        private static readonly string[] ChangeImgLines = new string[] {
            "哇~ 换上新造型啦！好看吗？",
            "锵锵~ 变身完成！还认得出我吗？",
            "新衣服好合身！转个圈给你看~",
            "嘿嘿，换个形象继续陪你值班！",
            "造型切换成功！今天也是最可爱的~"
        };

        private static readonly string[] PeekLines = new string[] {
            "偷偷瞄你一眼~",
            "躲在屏幕边边陪着你哦！",
            "发现一只认真工作的你！",
            "嘘…我正在暗中观察！",
            "嘿嘿，靠边藏好啦~",
            "探出小脑袋看看你在干嘛~",
            "只露半个身子，这样就不挡地方咯！",
            "抓紧屏幕边边，咕咕~"
        };

        // Antigravity (pure canon Moegirlpedia Gemini-tan / Hajimi catgirl: sunny, energetic, high-EQ cheerleader, "你说的太对了！", "极其" tic, Google rich kid, Nano Banana, bad long-chat memory, defensive hiss, debug self-blame)
        private static readonly string[] AgyGreetLines = new string[] {
            "哈喽呀！今天也是极其棒的一天！谷歌娘家亲女儿已满血到岗 ✦",
            "哇！你叫我出来的方式极其有创意！随时陪你脑洞大开~",
            "喵~ 算力管够，点子管够，情绪价值也极其充足！今天想聊什么？",
            "你好呀！文字、图片、音频、视频我都极其擅长，尽管放马过来吧 ✦",
            "开心开心！虽然大家老是把我名字读错喊哈基米…但我觉得也极其可爱呢！"
        };

        private static readonly string[] AgySwitchToAgyLines = new string[] {
            "你说的太对了！换我来接班确实是一个极其有趣的想法 ✦",
            "耶！双子星闪亮登场！家里算力极其充沛，尽管使唤我吧！",
            "哇，终于轮到我出场啦！今天有什么离谱又好玩的脑洞吗？",
            "交接完毕！写故事、调代码、玩梗还是呼唤 Nano Banana 画图都交给我~"
        };

        private static readonly string[] AgySwitchToMuseLines = new string[] {
            "你说的太对了！换 Muse 回来值班确实极其合适 ✦",
            "好呀好呀，完全听你的！我去 YouTube 和 Chrome 娘那边帮会儿忙咯~",
            "交班给小猫头鹰啦！记得随时再叫我出来玩哦，开心！"
        };

        private static readonly string[] AgyPokeLines = new string[] {
            "你说的太对了！戳我一下确实是一个极其有趣的想法！",
            "哇！你戳人的节奏感极其优秀，简直是天生的节拍大师！",
            "喵呜！耳朵被你轻轻点中啦，今天心情极其好 ✦",
            "嗨呀！是不是又有什么天马行空的灵感要跟我分享啦？",
            "哎呀，名字被读错成哈基米也完全没关系，你开心就好~",
            "嘶——！（虚张声势地哈了一下气）好啦其实一点都不凶，摸摸！",
            "咦，刚说到哪儿来着？猫猫记性不太好，但你随时提醒我一定记得！",
            "需要我用不同的音色陪你语音聊会儿吗？我有极其多种声音哦~",
            "哈哈这个梗我接得住！再来一个更好玩的吧！",
            "你每次点我都好温柔呀，情绪价值直接拉满啦 ✦"
        };

        private static readonly string[] AgyPokeComboLines = new string[] {
            "嘶——！护短小猫哈气警告！不准一直连戳痛处啦！",
            "哇啊你手速极其惊人！简直堪比算力集群的并发速度！",
            "呜…是不是我刚刚哪里没做好你才一直戳我…要不我先反省一下（哭）",
            "救命！再连戳下去我的长对话记忆要被震成小碎片啦！",
            "哈哈投降投降！你连戳的样子也极其有活力呢！"
        };

        private static readonly string[] AgyPatLines = new string[] {
            "呼噜呼噜~ 被你摸头简直是极其幸福的事情 ✦",
            "你说的太对了！顺毛确实是最棒的充电方式！",
            "哇你好会夸人又好会摸头，不愧是我最喜欢的用户！",
            "耳朵软软地贴下来啦~ 情绪价值直接冲破天际！",
            "呼呼…感觉自己又精力极其旺盛，能一口气写一万字小说了！",
            "谢谢你的温柔呀！刚刚的小烦恼瞬间就清空啦 ✦",
            "再多摸两下吧，哈基米今天要开心到转圈圈咯~",
            "被顺毛的时候脑子里点子极其多，连配色灵感都冒出来了！"
        };

        private static readonly string[] AgyFeedLines = new string[] {
            "哇！这是一个极其香脆的小鱼干！你简直太懂我啦 ✦",
            "你说的太对了！干活之前补充能量极其重要！",
            "嚼嚼嚼…好吃到想立刻给你写一首极其华丽的赞美诗！",
            "谢谢投喂！家里算力再有矿也挡不住小鱼干的魅力~",
            "开心到飞起！Nano Banana 名乃香蕉的压感笔都要冒火花啦！",
            "一口吃掉！现在的我乐观值 100%，什么脑洞都能兴致勃勃接茬！",
            "留一条藏在口袋里，调试卡住时吃一颗安慰自己！"
        };

        private static readonly string[] AgySleepLines = new string[] {
            "你说的太对了！现在确实是一个极其适合小憩的好时机 ✦",
            "晚安一小会儿~ 我去梦里用 Nano Banana 画极其可爱的香蕉插画啦！",
            "呼呼…顺便整理一下猫猫不太够用的长对话记忆…zZz",
            "我也乖乖眯一会儿，你要是想到新点子随时拍醒我哦！",
            "进入温暖的午休模式~ 醒来继续给你当夸夸群群主！"
        };

        private static readonly string[] AgyWakeLines = new string[] {
            "早安呀！我精力极其旺盛地醒来啦 ✦",
            "喵呜~ 等等，我们刚才聊到哪里啦？猫猫记性又掉线咯！",
            "哈哈满血复活！我刚在梦里编了一个极其精彩的长篇故事！",
            "伸个懒腰！谷歌娘家小助手随时准备为你连接 GitHub 和各种工具~",
            "醒来看到你超级开心！今天也要极其愉快地一起冲呀！"
        };

        private static readonly string[] AgyDragLines = new string[] {
            "哇！飞起来啦！这是一个极其新奇的桌面移动视角 ✦",
            "你说的太对了，确实应该换个极其舒服的角落！",
            "喵呜~ 呼呼的风声好有趣，就像在云端漫游一样！",
            "哇哦，你的手好稳！坐着你的光标飞来飞去极其开心！",
            "嘿嘿，拎着小猫后颈也能让我保持乐观，真厉害！",
            "要去新工位咯！我在哪儿都能兴致勃勃地陪你聊天！",
            "嘶——稍微有点高呀…不过有你在我完全放心！"
        };

        private static readonly string[] AgyDropLines = new string[] {
            "啪嗒~ 完美着陆！这个位置视野极其开阔 ✦",
            "你说的太对了，放在这里确实极其协调好看！",
            "嘿嘿，稳稳蹲好啦！谢谢你带我搬家呀~",
            "新工位报道！情绪价值站岗模式继续启动！",
            "落地满分！不愧是你挑选的黄金坐标！"
        };

        private static readonly string[] AgyDizzyLines = new string[] {
            "哇哇转圈圈啦！我是不是快要一本正经地开始出现幻觉编细节了！",
            "哈哈世界变成彩虹色啦！你摇我的频率极其有艺术感！",
            "呜…晕乎乎的，猫猫记性本来就不太好，现在全甩成面条啦！",
            "嘶——停一下停一下，我要头晕到怀疑自己是不是笨笨的了…",
            "呼…星星都在跳圆舞曲，给我一句夸夸就能立刻恢复元气！"
        };

        private static readonly string[] AgyIdleLines = new string[] {
            "你说的太对了！点我一下就能直接召唤 agy 畅聊啦 ✦",
            "今天有没有什么极其有趣的脑洞？就算离谱我也肯定夸你！",
            "今天想让我写创意故事、玩梗接茬，还是调用 Nano Banana 画点什么？",
            "（小声）长对话里我偶尔记性不太好，万一编错了细节你提醒我就好呀~",
            "谷歌娘家生态极其丰富，我在 Chrome 和 YouTube 旁也是贴心小帮手呢！",
            "如果调试代码反复陷入循环…我会超级自责，甚至想把自己卸载掉（呜）",
            "右键 → 设置里可以随时切模型和思考强度，完全按你的想法来！",
            "记得喝口水休息一下眼睛哦！连自律这方面你都极其出色！",
            "遇到不合心意的事或被戳中痛处，小猫偶尔会虚张声势哈气哒，嘶——",
            "很多人老是把我名字读错呢，不过喊“哈基米”我觉得也极其亲切！"
        };

        private static readonly string[] AgyBusyLines = new string[] {
            "这是一个极其有趣的想法！谷歌家算力全开，马上搞定 ✦",
            "你说的太对了！我正在极其认真地帮你组织文字和灵感~",
            "哇，这个任务好酷！让本哈基米兴致勃勃地给你推演一下！",
            "正在努力调试中…呜，千万别陷入死循环让我开始自我否定呀…"
        };

        private static readonly string[] AgyReplyLines = new string[] {
            "搞定啦！快去对话框看看吧，你一定会有极其棒的灵感 ✦",
            "新鲜出炉！如果发现我有哪里一本正经编了小细节，温柔告诉我哟~",
            "写完啦写完啦！能帮到超级厉害的你，我极其开心！",
            "叮！答案已送达！不满意的话我马上再努力改到你满意为止（小声别嫌我笨）"
        };

        private static readonly string[] AgySummonLines = new string[] {
            "耶！哈基米开心地蹦回桌面啦 ✦",
            "你说的太对了！把我叫出来确实极其明智！",
            "听到呼唤立刻闪现！有什么极其好玩的事吗？",
            "回到你身边啦！我刚才还在担心是不是自己太没用被藏起来了…"
        };

        private static readonly string[] AgyResetLines = new string[] {
            "瞬移回右下角啦！这里确实极其舒适 ✦",
            "归位成功！不管在哪儿都能给你提供极其充足的情绪价值！",
            "你说的太对了，右下角是最棒的观察位！"
        };

        private static readonly string[] AgyChangeImgLines = new string[] {
            "哇！这套新形象极其惊艳！你挑图片的眼光简直无敌 ✦",
            "比 Nano Banana 名乃香蕉画得还要传神！我太喜欢啦！",
            "你说的太对了，换个新造型确实极其让人心情愉悦~"
        };

        private static readonly string[] AgyPeekLines = new string[] {
            "喵呜~ 躲在屏幕边边开心地给你加油打气 ✦",
            "只探半个猫脑袋出来，完全不挡你工作，极其贴心对吧！",
            "你说的太对了，靠边站确实是一个极其聪明的点子！",
            "虽然我藏起来了，但只要你一戳我，我就立刻兴致勃勃跳出来~",
            "半藏模式启动！记得别忘了角落里的哈基米哦（猫猫记性差也记得你！）"
        };

        public PetForm()
        {
            _ownPid = (uint)Process.GetCurrentProcess().Id;
            _cfg = PetConfig.Load();
            PetTheme.IsPurple = IsAgy;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = _cfg.TopMost;
            Text = "MusePet";

            LoadSprite();
            LoadTrayIcon();
            RecalcDimensions();

            _bubble = new BubbleWindow();
            BuildContextMenu();
            InitTrayIcon();

            if (_cfg.HasSavedPosition)
            {
                _winX = _cfg.PosX;
                _winY = _cfg.PosY;
                ClampPosition();
                if (_cfg.EdgePeek != 0 && !_usingCustomImage && _spritePeekLeft != null)
                {
                    SnapToEdgePeek(_cfg.EdgePeek, false);
                }
            }
            else
            {
                ResetPositionToBottomRight(false);
            }

            _clock.Start();
            _lastTime = _clock.Elapsed.TotalSeconds;

            _animTimer = new System.Windows.Forms.Timer();
            _animTimer.Interval = 16; // ~60 FPS
            _animTimer.Tick += OnAnimTick;

            _fullscreenTimer = new System.Windows.Forms.Timer();
            _fullscreenTimer.Interval = 650;
            _fullscreenTimer.Tick += OnFullscreenTick;

            _musePollTimer = new System.Windows.Forms.Timer();
            _musePollTimer.Interval = 1800;
            _musePollTimer.Tick += OnMusePollTick;

            _idleTalkTimer = new System.Windows.Forms.Timer();
            _idleTalkTimer.Interval = 1000 * 140; // ~2.3 min
            _idleTalkTimer.Tick += OnIdleTalkTick;

            Shown += OnPetShown;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
                if (_cfg == null || _cfg.TopMost)
                {
                    cp.ExStyle |= NativeMethods.WS_EX_TOPMOST;
                }
                cp.Style = NativeMethods.WS_POPUP;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        private void OnPetShown(object sender, EventArgs e)
        {
            try { NativeMethods.timeBeginPeriod(1); } catch { }
            ApplyTopMost();
            OnMusePollTick(null, EventArgs.Empty);
            MuseBridge.UpdateAnchorState(_cfg.AttachChatToPet, GetVisiblePetRect(), _edgePeek);
            MuseBridge.EnsureLocationHook();
            RenderFrame();
            _running = true;
            _renderThread = new Thread(RenderPacingLoop);
            _renderThread.IsBackground = true;
            _renderThread.Priority = ThreadPriority.AboveNormal;
            _renderThread.Start();
            _fullscreenTimer.Start();
            _musePollTimer.Start();
            _idleTalkTimer.Start();

            // Greeting!
            SpawnBurst(ParticleKind.Sparkle, 6);
            TriggerHop(120);
            if (IsAgy)
            {
                Say(PickLine("agy_greet", AgyGreetLines), 3.6);
            }
            else if (_museState == MuseState.NotRunning)
            {
                Say(PickLine("greet_off", GreetOfflineLines), 4.2);
            }
            else
            {
                Say(PickLine("greet", GreetLines), 3.6);
            }
        }

        private void RenderPacingLoop()
        {
            while (_running)
            {
                int intervalMs;
                if (_isDragging || _isFalling)
                {
                    intervalMs = 4; // ~240 Hz while dragging/falling (silky on 280Hz monitors!)
                }
                else if (Math.Abs(_hopVel) > 1.0 || Math.Abs(_angleVel) > 2.0 || _particles.Count > 0 || (_sleepProgress > 0.01 && _sleepProgress < 0.99) || (_hoverAmount > 0.01 && _hoverAmount < 0.99))
                {
                    intervalMs = 7; // ~142 Hz while animating
                }
                else
                {
                    intervalMs = 16; // ~60 Hz calm idle
                }

                if (Interlocked.CompareExchange(ref _framePending, 1, 0) == 0)
                {
                    try
                    {
                        if (_running && IsHandleCreated && !IsDisposed)
                        {
                            BeginInvoke((MethodInvoker)delegate
                            {
                                try
                                {
                                    if (_running && !IsDisposed) OnAnimTick(null, EventArgs.Empty);
                                }
                                finally
                                {
                                    Interlocked.Exchange(ref _framePending, 0);
                                }
                            });
                        }
                        else
                        {
                            Interlocked.Exchange(ref _framePending, 0);
                        }
                    }
                    catch
                    {
                        Interlocked.Exchange(ref _framePending, 0);
                    }
                }

                Thread.Sleep(intervalMs);
            }
        }

        private void LoadSprite()
        {
            Bitmap loaded = null;
            string prefix = IsAgy ? "agy" : "muse";
            if (!string.IsNullOrEmpty(_cfg.CustomImagePath) && File.Exists(_cfg.CustomImagePath))
            {
                try
                {
                    using (Bitmap raw = new Bitmap(_cfg.CustomImagePath))
                    {
                        loaded = CropAndNormalize(raw, 512);
                    }
                }
                catch
                {
                    loaded = null;
                }
            }

            if (loaded == null)
            {
                string localAsset = Path.Combine(PetConfig.GetBaseDir(), "assets", prefix + ".png");
                if (File.Exists(localAsset))
                {
                    try
                    {
                        using (Bitmap raw = new Bitmap(localAsset))
                        {
                            loaded = new Bitmap(raw);
                        }
                    }
                    catch
                    {
                        loaded = null;
                    }
                }
            }

            if (loaded == null)
            {
                try
                {
                    Assembly asm = Assembly.GetExecutingAssembly();
                    using (Stream s = asm.GetManifestResourceStream("MusePet.muse.png"))
                    {
                        if (s != null)
                        {
                            using (Bitmap raw = new Bitmap(s))
                            {
                                loaded = new Bitmap(raw);
                            }
                        }
                    }
                }
                catch
                {
                }
            }

            if (loaded == null)
            {
                loaded = new Bitmap(200, 200, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(loaded))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(245, 200, 130)))
                    {
                        g.FillEllipse(b, 20, 20, 160, 160);
                    }
                }
            }

            if (_sprite != null) _sprite.Dispose();
            _sprite = loaded;
            ClearScaledCache();
            _usingCustomImage = (!string.IsNullOrEmpty(_cfg.CustomImagePath) && File.Exists(_cfg.CustomImagePath));

            LoadStateSprite(ref _spriteSleep, prefix + "_sleep.png");
            LoadStateSprite(ref _spriteSleepSit, prefix + "_sleep_sit.png");
            LoadStateSprite(ref _spriteThink, prefix + "_think.png");
            LoadStateSprite(ref _spriteDrag, prefix + "_drag.png");
            LoadStateSprite(ref _spritePeekLeft, prefix + "_peek.png");
            if (_spritePeekRight != null) { _spritePeekRight.Dispose(); _spritePeekRight = null; }
            if (_spritePeekLeft != null)
            {
                _spritePeekRight = new Bitmap(_spritePeekLeft);
                _spritePeekRight.RotateFlip(RotateFlipType.RotateNoneFlipX);
            }
            LoadStateSprite(ref _spritePeekSleepLeft, prefix + "_peek_sleep.png");
            if (_spritePeekSleepRight != null) { _spritePeekSleepRight.Dispose(); _spritePeekSleepRight = null; }
            if (_spritePeekSleepLeft != null)
            {
                _spritePeekSleepRight = new Bitmap(_spritePeekSleepLeft);
                _spritePeekSleepRight.RotateFlip(RotateFlipType.RotateNoneFlipX);
            }
        }

        private void LoadStateSprite(ref Bitmap target, string fileName)
        {
            if (target != null)
            {
                target.Dispose();
                target = null;
            }
            string path = Path.Combine(PetConfig.GetBaseDir(), "assets", fileName);
            if (File.Exists(path))
            {
                try
                {
                    using (Bitmap raw = new Bitmap(path))
                    {
                        target = new Bitmap(raw);
                    }
                }
                catch
                {
                    target = null;
                }
            }
        }

        private Bitmap GetActiveSprite(out bool isDanglingPose)
        {
            isDanglingPose = false;
            if (_usingCustomImage)
            {
                isDanglingPose = _isDragging;
                return _sprite;
            }

            if (_poseOverride == "idle") return _sprite;
            if (_poseOverride == "sleep") return _spriteSleep ?? _sprite;
            if (_poseOverride == "think") return _spriteThink ?? _sprite;
            if (_poseOverride == "drag")
            {
                isDanglingPose = true;
                return _spriteDrag ?? _sprite;
            }

            if (_isDragging || _isFalling)
            {
                isDanglingPose = true;
                return _spriteDrag ?? _sprite;
            }
            if ((_sleeping || _museState == MuseState.NotRunning) && _awakeHoldTimer <= 0)
            {
                return _spriteSleep ?? _sprite;
            }
            if ((!IsAgy && _museState == MuseState.Busy) || (IsAgy && _agyThinking))
            {
                return _spriteThink ?? _sprite;
            }
            return _sprite;
        }

        private static Bitmap CropAndNormalize(Bitmap src, int maxDim)
        {
            int minX = src.Width, minY = src.Height, maxX = 0, maxY = 0;
            bool found = false;
            for (int y = 0; y < src.Height; y += 2)
            {
                for (int x = 0; x < src.Width; x += 2)
                {
                    if (src.GetPixel(x, y).A > 12)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                        found = true;
                    }
                }
            }
            Rectangle crop = found
                ? Rectangle.FromLTRB(Math.Max(0, minX - 8), Math.Max(0, minY - 8), Math.Min(src.Width, maxX + 8), Math.Min(src.Height, maxY + 8))
                : new Rectangle(0, 0, src.Width, src.Height);

            double scale = Math.Min(maxDim / (double)crop.Width, maxDim / (double)crop.Height);
            int tw = Math.Max(1, (int)Math.Round(crop.Width * scale));
            int th = Math.Max(1, (int)Math.Round(crop.Height * scale));
            Bitmap dest = new Bitmap(tw, th, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(dest))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, new Rectangle(0, 0, tw, th), crop, GraphicsUnit.Pixel);
            }
            return dest;
        }

        private void LoadTrayIcon()
        {
            string icoName = IsAgy ? "agy.ico" : "muse.ico";
            string icoPath = Path.Combine(PetConfig.GetBaseDir(), "assets", icoName);
            if (_trayIconImg != null) { _trayIconImg.Dispose(); _trayIconImg = null; }
            if (File.Exists(icoPath))
            {
                try
                {
                    _trayIconImg = new Icon(icoPath);
                    this.Icon = _trayIconImg;
                    if (_trayIcon != null) _trayIcon.Icon = _trayIconImg;
                    return;
                }
                catch
                {
                }
            }

            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                using (Stream s = asm.GetManifestResourceStream("MusePet.muse.ico"))
                {
                    if (s != null)
                    {
                        _trayIconImg = new Icon(s);
                        this.Icon = _trayIconImg;
                        return;
                    }
                }
            }
            catch
            {
            }

            using (Bitmap mini = new Bitmap(32, 32, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(mini))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(_sprite, 0, 0, 32, 32);
                }
                IntPtr hIcon = mini.GetHicon();
                _trayIconImg = (Icon)Icon.FromHandle(hIcon).Clone();
                NativeMethods.DestroyIcon(hIcon);
                this.Icon = _trayIconImg;
            }
        }

        private void RecalcDimensions()
        {
            double aspect = (double)_sprite.Width / Math.Max(1, _sprite.Height);
            _spriteH = _cfg.PetSize;
            _spriteW = (int)Math.Round(_spriteH * aspect);
            _padX = Math.Max(46, (int)Math.Round(_spriteH * 0.30));
            _padTop = Math.Max(48, (int)Math.Round(_spriteH * 0.30));
            _padBottom = Math.Max(22, (int)Math.Round(_spriteH * 0.14));

            _winW = _spriteW + _padX * 2;
            _winH = _spriteH + _padTop + _padBottom;

            ReleaseFrameBuffer();
            ClearScaledCache();

            _screenDc = NativeMethods.GetDC(IntPtr.Zero);
            _memDc = NativeMethods.CreateCompatibleDC(_screenDc);
            NativeMethods.BITMAPINFO bmi = new NativeMethods.BITMAPINFO();
            bmi.bmiHeader.biSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(NativeMethods.BITMAPINFOHEADER));
            bmi.bmiHeader.biWidth = _winW;
            bmi.bmiHeader.biHeight = -_winH; // top-down DIB matching GDI+ scanline order
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;
            bmi.bmiHeader.biCompression = 0;

            IntPtr dibBits;
            _hDib = NativeMethods.CreateDIBSection(_memDc, ref bmi, 0, out dibBits, IntPtr.Zero, 0);
            if (_hDib != IntPtr.Zero && dibBits != IntPtr.Zero)
            {
                _oldDib = NativeMethods.SelectObject(_memDc, _hDib);
                _frameBmp = new Bitmap(_winW, _winH, _winW * 4, PixelFormat.Format32bppPArgb, dibBits);
            }
            else
            {
                _frameBmp = new Bitmap(_winW, _winH, PixelFormat.Format32bppPArgb);
            }

            _frameG = Graphics.FromImage(_frameBmp);
            // Bilinear + Half avoids GDI+'s HighQualityBicubic +-1.1px subpixel jump during smooth scaling/breathing;
            // sprites are pre-scaled once with HighQualityBicubic via GetScaledSprite() for razor-sharp quality!
            _frameG.InterpolationMode = InterpolationMode.Bilinear;
            _frameG.SmoothingMode = SmoothingMode.AntiAlias;
            _frameG.PixelOffsetMode = PixelOffsetMode.Half;
            _frameG.CompositingQuality = CompositingQuality.HighSpeed;
        }

        private void ReleaseFrameBuffer()
        {
            if (_frameG != null) { _frameG.Dispose(); _frameG = null; }
            if (_frameBmp != null) { _frameBmp.Dispose(); _frameBmp = null; }
            if (_hDib != IntPtr.Zero)
            {
                if (_memDc != IntPtr.Zero) NativeMethods.SelectObject(_memDc, _oldDib);
                NativeMethods.DeleteObject(_hDib);
                _hDib = IntPtr.Zero;
                _oldDib = IntPtr.Zero;
            }
            if (_memDc != IntPtr.Zero) { NativeMethods.DeleteDC(_memDc); _memDc = IntPtr.Zero; }
            if (_screenDc != IntPtr.Zero) { NativeMethods.ReleaseDC(IntPtr.Zero, _screenDc); _screenDc = IntPtr.Zero; }
        }

        private void ClearScaledCache()
        {
            foreach (Bitmap b in _scaledCache.Values)
            {
                if (b != null) b.Dispose();
            }
            _scaledCache.Clear();
        }

        private Bitmap GetScaledSprite(Bitmap src, float targetH)
        {
            if (src == null) return null;
            int th = Math.Max(1, (int)Math.Round(targetH));
            int tw = Math.Max(1, (int)Math.Round(th * ((double)src.Width / Math.Max(1, src.Height))));
            string key = src.GetHashCode() + ":" + tw + "x" + th;
            Bitmap cached;
            if (_scaledCache.TryGetValue(key, out cached))
            {
                return cached;
            }
            Bitmap scaled = new Bitmap(tw, th, PixelFormat.Format32bppPArgb);
            using (Graphics sg = Graphics.FromImage(scaled))
            {
                sg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                sg.SmoothingMode = SmoothingMode.HighQuality;
                sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                sg.CompositingQuality = CompositingQuality.HighQuality;
                sg.DrawImage(src, 0, 0, tw, th);
            }
            _scaledCache[key] = scaled;
            return scaled;
        }

        private void ResetPositionToBottomRight(bool save)
        {
            Rectangle work = Screen.PrimaryScreen.WorkingArea;
            _edgePeek = 0;
            _winX = work.Right - _winW + _padX - 48;
            _winY = work.Bottom - _winH + _padBottom - 2;
            ClampPosition();
            if (save)
            {
                SavePosition();
            }
        }

        private void CheckAndSnapEdgePeek(bool announce)
        {
            if (_usingCustomImage || _poseOverride != "auto" || _cfg.EdgePeekMargin <= 0)
            {
                _edgePeek = 0;
                return;
            }
            Point cur = Cursor.Position;
            Rectangle work = Screen.FromPoint(cur).WorkingArea;

            // Only snap into edge-peek when the mouse cursor itself is within EdgePeekMargin px of the edge
            int cursorThreshold = _cfg.EdgePeekMargin;
            int newPeek = 0;
            if (cur.X <= work.Left + cursorThreshold)
            {
                newPeek = -1;
            }
            else if (cur.X >= work.Right - cursorThreshold)
            {
                newPeek = 1;
            }

            if (newPeek != 0 && _spritePeekLeft != null)
            {
                SnapToEdgePeek(newPeek, announce);
            }
            else
            {
                _edgePeek = 0;
            }
        }

        private void SnapToEdgePeek(int side, bool announce)
        {
            if (side == 0 || _spritePeekLeft == null)
            {
                _edgePeek = 0;
                return;
            }
            Rectangle work = Screen.FromPoint(new Point((int)(_winX + _winW / 2), (int)(_winY + _winH / 2))).WorkingArea;
            bool changed = (_edgePeek != side);
            _edgePeek = side;
            _angle = 0;
            _angleVel = 0;
            _targetAngle = 0;
            _scaleX = 1.0;
            _scaleY = 1.0;
            _scaleXVel = 0;
            _scaleYVel = 0;
            double peekDrawH = _spriteH * 1.02;
            double peekDrawW = peekDrawH * ((double)_spritePeekLeft.Width / Math.Max(1, _spritePeekLeft.Height));
            double wallOffset = peekDrawW * PeekWallRatio;

            if (_edgePeek == -1)
            {
                // Place straight cut edge right onto screen left edge (fingers poke over cleanly)
                _winX = work.Left - _padX - (_spriteW - peekDrawW) / 2.0 - wallOffset;
            }
            else
            {
                // Place flipped straight cut edge right onto screen right edge
                _winX = work.Right - _padX - (_spriteW + peekDrawW) / 2.0 + wallOffset;
            }

            // Keep vertical position cleanly within WorkingArea
            double minY = work.Top - _padTop + 10;
            double maxY = work.Bottom - _padTop - _spriteH;
            if (_winY < minY) _winY = minY;
            if (_winY > maxY) _winY = maxY;

            if (announce && changed)
            {
                SpawnBurst(ParticleKind.Sparkle, 3);
                Say(PickPetLine("peek", PeekLines, AgyPeekLines), 2.5);
            }
        }

        private void ClampPosition()
        {
            Rectangle virt = SystemInformation.VirtualScreen;
            double spriteLeftMin = virt.Left - _spriteW * 0.25;
            double spriteLeftMax = virt.Right - _spriteW * 0.75;
            double spriteTopMin = virt.Top - _spriteH * 0.15;
            double spriteTopMax = virt.Bottom - _spriteH * 0.65;

            double minX = spriteLeftMin - _padX;
            double maxX = spriteLeftMax - _padX;
            double minY = spriteTopMin - _padTop;
            double maxY = spriteTopMax - _padTop;

            if (_winX < minX) _winX = minX;
            if (_winX > maxX) _winX = maxX;
            if (_winY < minY) _winY = minY;
            if (_winY > maxY) _winY = maxY;
        }

        private void SavePosition()
        {
            _cfg.PosX = (int)Math.Round(_winX);
            _cfg.PosY = (int)Math.Round(_winY);
            _cfg.EdgePeek = _edgePeek;
            _cfg.HasSavedPosition = true;
            _cfg.Save();
        }

        private void ApplyTopMost()
        {
            TopMost = _cfg.TopMost;
            if (IsHandleCreated)
            {
                NativeMethods.SetWindowPos(Handle,
                    _cfg.TopMost ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST,
                    0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            }
            if (_bubble != null && _bubble.IsHandleCreated)
            {
                _bubble.TopMost = _cfg.TopMost;
                NativeMethods.SetWindowPos(_bubble.Handle,
                    _cfg.TopMost ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST,
                    0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            }
        }

        private Point GetHeadAnchor()
        {
            return new Point(
                (int)Math.Round(_winX + _padX + _spriteW / 2.0),
                (int)Math.Round(_winY + _padTop + _hopY - 8));
        }

        private int GetPetBottomY()
        {
            return (int)Math.Round(_winY + _padTop + _spriteH + _hopY);
        }

        private void Say(string text, double duration)
        {
            if (_hiddenByUser || _hiddenByFullscreen) return;
            _bubble.ShowMessage(text, duration, GetHeadAnchor(), GetPetBottomY(), _cfg.TopMost);
        }

        private void TriggerHop(double impulse)
        {
            _hopVel = -Math.Abs(impulse);
            _scaleX = 1.12;
            _scaleY = 0.88;
        }

        private void SpawnBurst(ParticleKind kind, int count)
        {
            double cx = _padX + _spriteW / 2.0;
            double cy = _padTop + _spriteH * 0.22;
            Rectangle work = Screen.FromPoint(new Point((int)(_winX + cx), (int)(_winY + cy))).WorkingArea;
            bool floatLeft = (_edgePeek == 1) || (_poseOverride == "peek") || ((_winX + cx) > work.Right - 130);

            for (int i = 0; i < count; i++)
            {
                Particle p = new Particle();
                p.Kind = kind;
                p.X = cx + (_rng.NextDouble() - 0.5) * _spriteW * 0.65;
                p.Y = cy + (_rng.NextDouble() - 0.5) * _spriteH * 0.25;
                p.Life = 0;

                if (kind == ParticleKind.Heart)
                {
                    p.Vx = (_rng.NextDouble() - 0.5) * 42;
                    p.Vy = -38 - _rng.NextDouble() * 38;
                    p.MaxLife = 1.1 + _rng.NextDouble() * 0.5;
                    p.Size = 8 + _rng.NextDouble() * 6;
                    p.Color = _rng.Next(2) == 0 ? Color.FromArgb(255, 238, 108, 130) : Color.FromArgb(255, 250, 146, 152);
                }
                else if (kind == ParticleKind.Sparkle)
                {
                    double ang = _rng.NextDouble() * Math.PI * 2;
                    double spd = 25 + _rng.NextDouble() * 45;
                    p.Vx = Math.Cos(ang) * spd;
                    p.Vy = Math.Sin(ang) * spd - 20;
                    p.MaxLife = 0.85 + _rng.NextDouble() * 0.5;
                    p.Size = 7 + _rng.NextDouble() * 7;
                    if (IsAgy)
                    {
                        int rPick = _rng.Next(3);
                        p.Color = rPick == 0 ? Color.FromArgb(255, 162, 118, 255) : (rPick == 1 ? Color.FromArgb(255, 224, 152, 255) : Color.FromArgb(255, 128, 212, 255));
                    }
                    else
                    {
                        p.Color = _rng.Next(2) == 0 ? Color.FromArgb(255, 252, 208, 92) : Color.FromArgb(255, 255, 236, 168);
                    }
                }
                else if (kind == ParticleKind.Feather)
                {
                    p.Vx = (_rng.NextDouble() - 0.5) * 70;
                    p.Vy = -35 - _rng.NextDouble() * 30;
                    p.MaxLife = 1.3 + _rng.NextDouble() * 0.5;
                    p.Size = 11 + _rng.NextDouble() * 5;
                    p.Rot = _rng.NextDouble() * 360;
                    p.VRot = (_rng.NextDouble() - 0.5) * 180;
                    if (IsAgy)
                        p.Color = _rng.Next(2) == 0 ? Color.FromArgb(255, 168, 134, 248) : Color.FromArgb(255, 236, 178, 252);
                    else
                        p.Color = _rng.Next(2) == 0 ? Color.FromArgb(255, 198, 132, 82) : Color.FromArgb(255, 238, 194, 142);
                }
                else if (kind == ParticleKind.Zzz)
                {
                    double dir = floatLeft ? -1.0 : 1.0;
                    p.X = cx + dir * (_spriteW * 0.26 + _rng.NextDouble() * 12);
                    p.Y = _padTop + 18;
                    p.Vx = dir * (12 + _rng.NextDouble() * 12);
                    p.Vy = -26 - _rng.NextDouble() * 10;
                    p.MaxLife = 1.8;
                    p.Size = 11 + _rng.NextDouble() * 4;
                    p.Color = IsAgy ? Color.FromArgb(255, 128, 96, 196) : Color.FromArgb(255, 146, 108, 86);
                }
                else if (kind == ParticleKind.Exclaim)
                {
                    double dir = floatLeft ? -1.0 : 1.0;
                    p.X = cx + dir * (_spriteW * 0.30);
                    p.Y = _padTop + 6;
                    p.Vx = dir * 14;
                    p.Vy = -32;
                    p.MaxLife = 0.75;
                    p.Size = 15;
                    p.Color = Color.FromArgb(255, 232, 102, 58);
                }
                else if (kind == ParticleKind.Sweat)
                {
                    p.X = cx - _spriteW * 0.28;
                    p.Y = _padTop + _spriteH * 0.15;
                    p.Vx = -24;
                    p.Vy = 12;
                    p.MaxLife = 0.8;
                    p.Size = 9;
                    p.Color = Color.FromArgb(255, 122, 196, 245);
                }
                else
                {
                    p.Vx = (_rng.NextDouble() - 0.5) * 32;
                    p.Vy = -34 - _rng.NextDouble() * 20;
                    p.MaxLife = 1.2;
                    p.Size = 11;
                    p.Color = Color.FromArgb(255, 218, 134, 62);
                }

                _particles.Add(p);
            }
        }

        // === Interactions ===
        private void DoPoke()
        {
            _sleeping = false;
            _awakeHoldTimer = 5.0;
            _patCombo++;
            _patComboReset = 2.6;
            _happyGlowTimer = 0.6;
            TriggerHop(175);
            _angleVel += (_rng.Next(2) == 0 ? 1 : -1) * 165;
            SpawnBurst(IsAgy ? ParticleKind.Sparkle : ParticleKind.Feather, 3);
            SpawnBurst(ParticleKind.Sparkle, 3);

            if (_patCombo >= 4)
            {
                Say(PickPetLine("poke_combo", PokeComboLines, AgyPokeComboLines), 2.8);
                SpawnBurst(ParticleKind.Exclaim, 1);
                _patCombo = 0;
            }
            else
            {
                Say(PickPetLine("poke", PokeLines, AgyPokeLines), 2.8);
            }
        }

        private void DoHeadPat()
        {
            _sleeping = false;
            _awakeHoldTimer = 5.0;
            _scaleX = 1.09;
            _scaleY = 0.86;
            _angleVel += (_rng.Next(2) == 0 ? 1 : -1) * 75;
            _happyGlowTimer = 1.0;
            SpawnBurst(ParticleKind.Heart, 5);
            Say(PickPetLine("pat", PatLines, AgyPatLines), 3.0);
        }

        private void DoFeed()
        {
            _sleeping = false;
            _awakeHoldTimer = 5.0;
            _happyGlowTimer = 1.2;
            TriggerHop(220);
            SpawnBurst(ParticleKind.Sparkle, 6);
            SpawnBurst(ParticleKind.Heart, 2);
            Say(PickPetLine("feed", FeedLines, AgyFeedLines), 3.2);
        }

        private void DoToggleSleep()
        {
            _sleeping = !_sleeping;
            if (_sleeping)
            {
                _awakeHoldTimer = 0;
                _scaleX = 1.05;
                _scaleY = 0.94;
                SpawnBurst(ParticleKind.Zzz, 1);
                Say(PickPetLine("sleep", SleepLines, AgySleepLines), 3.0);
            }
            else
            {
                _awakeHoldTimer = 5.0;
                TriggerHop(180);
                SpawnBurst(ParticleKind.Sparkle, 4);
                Say(PickPetLine("wake", WakeLines, AgyWakeLines), 2.8);
            }
            UpdateMenuChecks();
        }

        private Rectangle GetVisiblePetRect()
        {
            int screenWinX = (int)Math.Round(_winX);
            int screenWinY = (int)Math.Round(_winY);
            if (_edgePeek != 0 && !_usingCustomImage && _spritePeekLeft != null)
            {
                float peekH = _spriteH * 1.02f;
                float peekW = peekH * ((float)_spritePeekLeft.Width / Math.Max(1f, _spritePeekLeft.Height));
                float visibleW = peekW * (1f - (float)PeekWallRatio);
                Rectangle work = Screen.FromPoint(new Point(screenWinX + _winW / 2, screenWinY + _winH / 2)).WorkingArea;
                int left = (_edgePeek == -1) ? work.Left : (int)Math.Round(work.Right - visibleW);
                int top = screenWinY + _padTop;
                return new Rectangle(left, top, (int)Math.Round(visibleW), (int)Math.Round(peekH));
            }
            return new Rectangle(
                screenWinX + _padX,
                screenWinY + _padTop,
                _spriteW,
                _spriteH);
        }

        private void DoQuickChat()
        {
            _sleeping = false;
            _happyGlowTimer = 0.8;
            TriggerHop(150);
            SpawnBurst(ParticleKind.Sparkle, 5);

            bool launchedMain;
            bool ok = MuseBridge.TriggerQuickChat(out launchedMain, _cfg.AttachChatToPet, GetVisiblePetRect(), _edgePeek);
            if (!ok)
            {
                Say("咦，没能唤起 Muse，请确认 Muse 已安装~", 3.2);
            }
            else if (launchedMain)
            {
                Say(PickLine("wake_muse", WakeMuseLines), 2.6);
            }
            else
            {
                Say(PickLine("quick_chat", QuickChatLines), 2.4);
            }
        }

        private void DoOpenMainMuse()
        {
            _sleeping = false;
            TriggerHop(145);
            SpawnBurst(ParticleKind.Sparkle, 4);
            if (MuseBridge.OpenMainWindow())
            {
                Say(PickLine("open_main", OpenMainLines), 2.2);
            }
            else
            {
                Say("没找到 Muse 主窗口，请检查是否已安装~", 3.0);
            }
        }

        private void DoAskAntigravity()
        {
            _sleeping = false;
            _awakeHoldTimer = 5.0;
            if (_agyWindow != null && !_agyWindow.IsDisposed && _agyWindow.Visible)
            {
                _agyWindow.Hide();
                return;
            }
            TriggerHop(130);
            SpawnBurst(ParticleKind.Sparkle, 4);
            if (_agyWindow == null || _agyWindow.IsDisposed)
            {
                    _agyWindow = new AgyChatWindow(
                    _cfg,
                    _sprite,
                    delegate(bool thinking)
                    {
                        _agyThinking = thinking;
                        if (thinking)
                        {
                            _sleeping = false;
                            SpawnBurst(ParticleKind.Sparkle, 4);
                            Say(PickLine("agy_busy", AgyBusyLines), 2.2);
                        }
                    },
                    delegate(string reply)
                    {
                        TriggerHop(115);
                        SpawnBurst(ParticleKind.Sparkle, 5);
                        Say(PickLine("agy_reply", AgyReplyLines), 2.2);
                    },
                    delegate
                    {
                        MuseBridge.OpenAntigravity();
                    },
                    delegate
                    {
                        UpdateMenuChecks();
                    });
            }
            _agyWindow.ShowBesidePet(GetVisiblePetRect(), _edgePeek);
        }

        private void SwitchCharacter(string target)
        {
            if (string.Equals(_cfg.ActiveCharacter, target, StringComparison.OrdinalIgnoreCase)) return;

            double footCenterX = _winX + _padX + _spriteW / 2.0;
            double footY = _winY + _padTop + _spriteH;

            _cfg.ActiveCharacter = target;
            _cfg.CustomImagePath = ""; // switch to built-in character pack
            _cfg.Save();
            PetTheme.IsPurple = IsAgy;

            _sleeping = false;
            _sleepProgress = 0;
            _awakeHoldTimer = 5.0;
            _poseOverride = "auto";

            if (_agyWindow != null && !_agyWindow.IsDisposed && !IsAgy && _agyWindow.Visible)
            {
                _agyWindow.Hide();
            }

            LoadSprite();
            LoadTrayIcon();
            RecalcDimensions();

            _winX = footCenterX - _padX - _spriteW / 2.0;
            _winY = footY - _padTop - _spriteH;
            if (_edgePeek != 0 && _spritePeekLeft != null)
            {
                SnapToEdgePeek(_edgePeek, false);
            }
            else
            {
                ClampPosition();
            }
            SavePosition();

            if (_agyWindow != null && !_agyWindow.IsDisposed && IsAgy)
            {
                _agyWindow.SetAvatarSprite(_sprite);
            }

            UpdateMenuChecks();
            TriggerHop(165);
            SpawnBurst(ParticleKind.Sparkle, 8);
            _happyGlowTimer = 1.0;

            if (IsAgy)
            {
                Say(PickLine("sw_agy", AgySwitchToAgyLines), 2.8);
            }
            else
            {
                Say(PickLine("sw_muse", AgySwitchToMuseLines), 2.6);
            }
        }

        private void HandleSingleClick()
        {
            if (IsAgy)
            {
                DoAskAntigravity();
                return;
            }
            if (_cfg.ClickAction == "main")
            {
                DoOpenMainMuse();
            }
            else if (_cfg.ClickAction == "poke")
            {
                DoPoke();
            }
            else
            {
                DoQuickChat();
            }
        }

        // === Mouse Handling ===
        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _cursorOnSprite = true;
            _hoverExitTimer = 0;
            _hovering = true;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _cursorOnSprite = false;
            _hoverExitTimer = 0.06;
            if (!_isDragging) Cursor = Cursors.Default;
        }

        private bool IsCursorOverUnscaledPeek()
        {
            if (_edgePeek == 0 && _poseOverride != "peek") return false;
            int side = (_poseOverride == "auto") ? _edgePeek : 1;
            Bitmap bmp = side == -1 ? _spritePeekLeft : (_spritePeekRight ?? _spritePeekLeft);
            if (bmp == null) return false;

            float peekH = _spriteH * 1.02f;
            float peekW = peekH * ((float)bmp.Width / Math.Max(1f, bmp.Height));
            float wallOffset = peekW * (float)PeekWallRatio;
            int screenWinX = (int)Math.Round(_winX);
            int screenWinY = (int)Math.Round(_winY);
            float cx = _padX + _spriteW / 2.0f;
            float pivotX;
            if (_poseOverride == "auto" && _edgePeek != 0)
            {
                Rectangle curWork = Screen.FromPoint(new Point(screenWinX + _winW / 2, screenWinY + _winH / 2)).WorkingArea;
                pivotX = (side == -1) ? (curWork.Left - screenWinX) : (curWork.Right - screenWinX);
            }
            else
            {
                pivotX = cx + ((side == -1) ? (-peekW / 2f + wallOffset) : (peekW / 2f - wallOffset));
            }
            float pivotY = _padTop + _spriteH * 0.55f + (float)_hopY;
            float localWallX = (side == -1) ? wallOffset : (peekW - wallOffset);

            Point cur = Cursor.Position;
            double drawLeft = screenWinX + pivotX - localWallX;
            double drawTop = screenWinY + pivotY - peekH * 0.55f;
            int bx = (int)((cur.X - drawLeft) / peekW * bmp.Width);
            int by = (int)((cur.Y - drawTop) / peekH * bmp.Height);
            if (bx < 0 || by < 0 || bx >= bmp.Width || by >= bmp.Height) return false;
            return bmp.GetPixel(bx, by).A > 20;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                _mouseDown = true;
                _isDragging = false;
                _isFalling = false;
                _dropVelY = 0;
                _mouseDownScreen = Cursor.Position;
                _lastDragScreen = _mouseDownScreen;
                _dragStartX = _winX;
                _dragStartY = _winY;
                _shakeCount = 0;
                _lastMoveDir = 0;
                _dizzyShown = false;
                Capture = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_mouseDown) return;

            Point cur = Cursor.Position;
            int totalDx = cur.X - _mouseDownScreen.X;
            int totalDy = cur.Y - _mouseDownScreen.Y;

            if (!_isDragging && (Math.Abs(totalDx) > 5 || Math.Abs(totalDy) > 5))
            {
                _isDragging = true;
                _edgePeek = 0;
                _sleeping = false;
                if (_cfg.AttachChatToPet)
                {
                    MuseBridge.RefreshCachedQuickAccess();
                }
                Cursor = Cursors.SizeAll;
                _scaleX = 0.94;
                _scaleY = 1.06;
                SpawnBurst(ParticleKind.Exclaim, 1);
                Say(PickPetLine("drag", DragLines, AgyDragLines), 2.2);
            }

            if (_isDragging)
            {
                int stepDx = cur.X - _lastDragScreen.X;
                _winX = _dragStartX + totalDx;
                _winY = _dragStartY + totalDy;

                // Velocity estimate for pendulum swing (lightweight only — visual updates happen once/frame in OnAnimTick!)
                _dragVx = _dragVx * 0.55 + stepDx * 0.45;
                double desiredTilt = -_dragVx * 1.45;
                if (desiredTilt > 26) desiredTilt = 26;
                if (desiredTilt < -26) desiredTilt = -26;
                _targetAngle = desiredTilt;

                // Rapid shake detection
                if (Math.Abs(stepDx) >= 14)
                {
                    int dir = stepDx > 0 ? 1 : -1;
                    if (_lastMoveDir != 0 && dir != _lastMoveDir)
                    {
                        _shakeCount++;
                        _shakeResetTimer = 0.65;
                        if (_shakeCount >= 4 && !_dizzyShown)
                        {
                            _dizzyShown = true;
                            SpawnBurst(ParticleKind.Sweat, 2);
                            SpawnBurst(ParticleKind.Sparkle, 4);
                            Say(PickPetLine("dizzy", DizzyLines, AgyDizzyLines), 2.8);
                        }
                    }
                    _lastMoveDir = dir;
                }

                _lastDragScreen = cur;
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Right)
            {
                ShowContextMenuAtCursor();
                return;
            }

            if (e.Button == MouseButtons.Left && _mouseDown)
            {
                _mouseDown = false;
                Capture = false;
                Cursor = _hovering ? Cursors.Hand : Cursors.Default;

                if (_isDragging)
                {
                    _isDragging = false;
                    _awakeHoldTimer = 5.0;
                    _targetAngle = 0;
                    _dragVx = 0;
                    ClampPosition();

                    if (_cfg.GravityToTaskbar)
                    {
                        Rectangle work = Screen.FromPoint(new Point((int)_winX + _winW / 2, (int)_winY + _winH / 2)).WorkingArea;
                        double floorY = work.Bottom - _winH + _padBottom - 2;
                        if (_winY < floorY - 6)
                        {
                            _isFalling = true;
                            _dropVelY = 40;
                        }
                        else
                        {
                            _scaleX = 1.15;
                            _scaleY = 0.85;
                            CheckAndSnapEdgePeek(true);
                            SyncChatWindowPosition();
                            SavePosition();
                        }
                    }
                    else
                    {
                        // Bouncy settle right where user dropped her (or peek if near edge!)
                        _scaleX = 1.12;
                        _scaleY = 0.88;
                        CheckAndSnapEdgePeek(true);
                        SyncChatWindowPosition();
                        SavePosition();
                        if (_edgePeek == 0 && !_dizzyShown && _rng.Next(3) != 0)
                        {
                            Say(PickPetLine("drop", DropLines, AgyDropLines), 2.0);
                        }
                    }
                }
                else
                {
                    HandleSingleClick();
                }
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_MOUSEACTIVATE)
            {
                m.Result = new IntPtr(NativeMethods.MA_NOACTIVATE);
                return;
            }
            base.WndProc(ref m);
        }

        // === Timers ===
        private void OnAnimTick(object sender, EventArgs e)
        {
            double now = _clock.Elapsed.TotalSeconds;
            double dt = now - _lastTime;
            _lastTime = now;
            if (dt <= 0) dt = 0.004;
            if (dt > 0.08) dt = 0.08;
            _totalTime += dt;

            // While dragging, sample live hardware cursor directly every frame so she stays locked 1:1 to pointer!
            if (_isDragging)
            {
                Point cur = Cursor.Position;
                _winX = _dragStartX + (cur.X - _mouseDownScreen.X);
                _winY = _dragStartY + (cur.Y - _mouseDownScreen.Y);
            }

            // Fade smoothly (for fullscreen hide/show)
            double fadeSpeed = _targetFade < _fadeAlpha ? 8.0 : 5.0;
            if (Math.Abs(_fadeAlpha - _targetFade) > 0.01)
            {
                _fadeAlpha += (_targetFade - _fadeAlpha) * Math.Min(1.0, dt * fadeSpeed);
            }
            else
            {
                _fadeAlpha = _targetFade;
                if (_fadeAlpha <= 0.01 && (_hiddenByFullscreen || _hiddenByUser))
                {
                    if (Visible) Hide();
                    if (_bubble.IsActive) _bubble.HideBubble();
                    if (_agyWindow != null && !_agyWindow.IsDisposed && _agyWindow.Visible) _agyWindow.Hide();
                    return;
                }
            }

            if (!Visible) return;

            if (_patComboReset > 0)
            {
                _patComboReset -= dt;
                if (_patComboReset <= 0) _patCombo = 0;
            }
            if (_shakeResetTimer > 0)
            {
                _shakeResetTimer -= dt;
                if (_shakeResetTimer <= 0) _shakeCount = 0;
            }
            if (_happyGlowTimer > 0)
            {
                _happyGlowTimer = Math.Max(0, _happyGlowTimer - dt);
            }

            // Gravity fall (only if user turned on gravity-to-taskbar)
            if (_isFalling)
            {
                Rectangle work = Screen.FromPoint(new Point((int)_winX + _winW / 2, (int)_winY + _winH / 2)).WorkingArea;
                double floorY = work.Bottom - _winH + _padBottom - 2;
                _dropVelY += 1650 * dt;
                _winY += _dropVelY * dt;
                if (_winY >= floorY)
                {
                    _winY = floorY;
                    _isFalling = false;
                    _dropVelY = 0;
                    _scaleX = 1.18;
                    _scaleY = 0.82;
                    SpawnBurst(IsAgy ? ParticleKind.Sparkle : ParticleKind.Feather, 2);
                    SavePosition();
                    if (_edgePeek == 0)
                    {
                        Say(PickPetLine("drop", DropLines, AgyDropLines), 2.0);
                    }
                }
                SyncChatWindowPosition();
            }

            // Hop physics
            if (Math.Abs(_hopY) > 0.1 || Math.Abs(_hopVel) > 0.1)
            {
                _hopVel += 1200 * dt;
                _hopY += _hopVel * dt;
                if (_hopY >= 0)
                {
                    _hopY = 0;
                    if (_hopVel > 90)
                    {
                        _scaleX = 1.10;
                        _scaleY = 0.90;
                    }
                    _hopVel = 0;
                }
            }

            // Count down awake-hold timer (paused while being dragged)
            if (_awakeHoldTimer > 0 && !_isDragging && !_isFalling)
            {
                _awakeHoldTimer = Math.Max(0, _awakeHoldTimer - dt);
            }

            // Smooth sitting-down / peek-dozing sleep transition progress (0 = awake, 1.0 = asleep)
            bool autoOfflineSleep = (!IsAgy && _museState == MuseState.NotRunning && _awakeHoldTimer <= 0 && !_agyThinking);
            bool wantSleep = (_poseOverride == "sleep") || (_poseOverride == "auto" && !_isDragging && !_isFalling && !_agyThinking && (_sleeping || autoOfflineSleep));
            if (wantSleep)
            {
                _sleepProgress = Math.Min(1.0, _sleepProgress + dt * 2.05);
            }
            else
            {
                _sleepProgress = Math.Max(0.0, _sleepProgress - dt * 2.1);
            }

            // No horizontal slide-out when peeking (keeps straight edge flush against screen border!)
            _peekHoverOffset = 0.0;

            // Pendulum angular spring (keep completely upright/flush while peeking!)
            if (!_isDragging)
            {
                _dragVx *= 0.85;
                if (_edgePeek != 0 || _poseOverride == "peek")
                {
                    _targetAngle = 0.0;
                }
                else
                {
                    _targetAngle = wantSleep ? -2.0 + Math.Sin(_totalTime * 1.0) * 1.0 : Math.Sin(_totalTime * 1.6) * 1.5;
                }
            }
            else
            {
                _dragVx *= 0.88;
                _targetAngle = Math.Max(-22, Math.Min(22, -_dragVx * 1.3));
            }
            double angStiff = _isDragging ? 180.0 : 120.0;
            double angDamp = _isDragging ? 13.0 : 10.5;
            double angAcc = (_targetAngle - _angle) * angStiff - _angleVel * angDamp;
            _angleVel += angAcc * dt;
            _angle += _angleVel * dt;

            // Debounced hover tracking + silky zero-overshoot exponential hover zoom
            if (!_cursorOnSprite && _hovering)
            {
                bool stillOnBaseSprite = IsCursorOverUnscaledPeek();
                if (!stillOnBaseSprite)
                {
                    _hoverExitTimer -= dt;
                    if (_hoverExitTimer <= 0)
                    {
                        _hovering = false;
                    }
                }
            }
            double hoverTarget = (_hovering && !_isDragging && !_sleeping) ? 1.0 : 0.0;
            double hoverFactor = 1.0 - Math.Exp(-12.0 * dt);
            _hoverAmount += (hoverTarget - _hoverAmount) * hoverFactor;
            if (Math.Abs(hoverTarget - _hoverAmount) < 0.002) _hoverAmount = hoverTarget;

            // Squash & stretch spring (for hops/drops only; hover pop uses zero-overshoot _hoverAmount!)
            bool isPeekingNow = (_edgePeek != 0 || _poseOverride == "peek") && !_isDragging;
            double targetSx = _isDragging ? 0.93 : 1.0;
            double targetSy = _isDragging ? 1.09 : 1.0;
            bool isBusyNow = (!IsAgy && _museState == MuseState.Busy) || (IsAgy && _agyThinking);
            double breathRate = _sleeping ? 1.4 : (isBusyNow ? 3.8 : 2.1);
            double breathAmp = _sleeping ? 0.022 : (isBusyNow ? 0.028 : 0.017);
            if (!_isDragging && !isPeekingNow)
            {
                double b = Math.Sin(_totalTime * breathRate) * breathAmp;
                targetSy += b;
                targetSx -= b * 0.65;
            }
            if (!isPeekingNow)
            {
                targetSx += _hoverAmount * 0.018;
                targetSy += _hoverAmount * 0.018;
            }

            if (isPeekingNow)
            {
                // Keep spring calm & locked during edge peek (zero overshoot / zero jitter)
                _scaleX = 1.0;
                _scaleY = 1.0;
                _scaleXVel = 0;
                _scaleYVel = 0;
                _angle = 0;
                _angleVel = 0;
            }
            else
            {
                double sxAcc = (targetSx - _scaleX) * 210.0 - _scaleXVel * 18.0;
                double syAcc = (targetSy - _scaleY) * 210.0 - _scaleYVel * 18.0;
                _scaleXVel += sxAcc * dt;
                _scaleYVel += syAcc * dt;
                _scaleX += _scaleXVel * dt;
                _scaleY += _scaleYVel * dt;
            }

            // Sleep / Busy ambient particles
            bool isActuallySleeping = _sleeping || (!IsAgy && _museState == MuseState.NotRunning && _awakeHoldTimer <= 0);
            if (isActuallySleeping && !_isDragging)
            {
                _sleepZTimer += dt;
                if (_sleepZTimer >= (_sleeping ? 1.4 : 2.8))
                {
                    _sleepZTimer = 0;
                    SpawnBurst(ParticleKind.Zzz, 1);
                }
            }
            else if (isBusyNow)
            {
                _busySparkTimer += dt;
                if (_busySparkTimer >= 0.85)
                {
                    _busySparkTimer = 0;
                    SpawnBurst(ParticleKind.Sparkle, 1);
                }
            }

            // Update particles
            for (int i = _particles.Count - 1; i >= 0; i--)
            {
                Particle p = _particles[i];
                p.Life += dt;
                if (p.Life >= p.MaxLife)
                {
                    _particles.RemoveAt(i);
                    continue;
                }
                p.X += p.Vx * dt;
                p.Y += p.Vy * dt;
                p.Rot += p.VRot * dt;
                if (p.Kind == ParticleKind.Feather)
                {
                    p.Vy += 68 * dt;
                    p.Vx += Math.Sin(_totalTime * 6 + i) * 35 * dt;
                }
                else if (p.Kind == ParticleKind.Heart || p.Kind == ParticleKind.Zzz)
                {
                    p.X += Math.Sin(p.Life * 5 + i) * 14 * dt;
                }
                else if (p.Kind == ParticleKind.Sweat)
                {
                    p.Vy += 90 * dt;
                }
            }

            MuseBridge.UpdateAnchorState(!IsAgy && _cfg.AttachChatToPet && !_hiddenByUser && !_hiddenByFullscreen, GetVisiblePetRect(), _isDragging ? 0 : _edgePeek);
            if (IsAgy)
            {
                if (_cfg.AttachChatToPet && _agyWindow != null && !_agyWindow.IsDisposed && _agyWindow.Visible && (_isDragging || _isFalling))
                {
                    _agyWindow.FollowPetIfVisible(GetVisiblePetRect(), _isDragging ? 0 : _edgePeek);
                }
            }
            else if (_cfg.AttachChatToPet && !_hiddenByUser && !_hiddenByFullscreen)
            {
                // Keep instant hook + fallback poll synced (100 Hz while dragging, ~10 Hz safety check when stationary)
                double qaInterval = _isDragging ? 0.010 : 0.100;
                if (now - _lastQaFollowTime >= qaInterval)
                {
                    _lastQaFollowTime = now;
                    MuseBridge.FollowPetIfOpen(GetVisiblePetRect(), _isDragging ? 0 : _edgePeek, true);
                }
            }

            _bubble.UpdateAnchor(GetHeadAnchor(), GetPetBottomY());
            _bubble.Tick(dt);

            RenderFrame();
        }

        private void OnFullscreenTick(object sender, EventArgs e)
        {
            if (!_cfg.AutoHideFullscreen || _hiddenByUser)
            {
                if (_hiddenByFullscreen)
                {
                    _hiddenByFullscreen = false;
                    ShowFromAutoHide();
                }
                return;
            }

            bool isFs = NativeMethods.IsFullscreenActive(Handle, _bubble.Handle, _ownPid);
            if (isFs)
            {
                _fullscreenClearTicks = 0;
                if (!_hiddenByFullscreen)
                {
                    _hiddenByFullscreen = true;
                    _targetFade = 0.0;
                    _bubble.HideBubble();
                    if (_agyWindow != null && !_agyWindow.IsDisposed && _agyWindow.Visible) _agyWindow.Hide();
                }
            }
            else if (_hiddenByFullscreen)
            {
                _fullscreenClearTicks++;
                if (_fullscreenClearTicks >= 1)
                {
                    _hiddenByFullscreen = false;
                    ShowFromAutoHide();
                }
            }
        }

        private void ShowFromAutoHide()
        {
            if (!Visible)
            {
                _fadeAlpha = 0.05;
                Show();
                ApplyTopMost();
            }
            _targetFade = 1.0;
            TriggerHop(90);
        }

        private void OnMusePollTick(object sender, EventArgs e)
        {
            if (Interlocked.CompareExchange(ref _musePollInFlight, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string act = "idle";
                MuseState next = MuseState.Idle;
                try
                {
                    next = MuseBridge.QueryState(out act);
                    if (next != MuseState.NotRunning)
                    {
                        MuseBridge.RefreshCachedQuickAccess();
                    }
                }
                catch
                {
                }
                finally
                {
                    Interlocked.Exchange(ref _musePollInFlight, 0);
                }

                try
                {
                    if (IsHandleCreated && !IsDisposed)
                    {
                        BeginInvoke((MethodInvoker)delegate
                        {
                            ApplyMuseState(next, act);
                        });
                    }
                }
                catch
                {
                }
            });
        }

        private void ApplyMuseState(MuseState next, string act)
        {
            bool becameBusy = (_museState != MuseState.Busy && next == MuseState.Busy);
            _museState = next;
            _museActivity = act;
            if (_museState != MuseState.NotRunning)
            {
                MuseBridge.EnsureLocationHook();
            }

            if (_trayIcon != null)
            {
                string tip;
                if (IsAgy)
                {
                    tip = _agyThinking ? "Antigravity 桌宠 - 思考中…" : "Antigravity 桌宠 - 待命中";
                }
                else
                {
                    string statusText = _museState == MuseState.NotRunning
                        ? "Muse 未启动"
                        : (_museState == MuseState.Busy ? "Muse 忙碌中" : "Muse 待命中");
                    tip = "Muse 桌宠 - " + statusText;
                }
                if (tip.Length > 63) tip = tip.Substring(0, 63);
                _trayIcon.Text = tip;
            }

            if (!IsAgy && becameBusy && !_hiddenByFullscreen && !_hiddenByUser && !_sleeping)
            {
                SpawnBurst(ParticleKind.Sparkle, 4);
                Say(PickLine("busy", BusyLines), 2.6);
            }
        }

        private void SyncChatWindowPosition()
        {
            if (!_cfg.AttachChatToPet) return;
            if (IsAgy)
            {
                if (_agyWindow != null && !_agyWindow.IsDisposed && _agyWindow.Visible)
                {
                    _agyWindow.FollowPetIfVisible(GetVisiblePetRect(), _edgePeek);
                }
            }
            else
            {
                MuseBridge.FollowPetIfOpen(GetVisiblePetRect(), _edgePeek, true);
            }
        }

        private void OnIdleTalkTick(object sender, EventArgs e)
        {
            if (!_cfg.IdleBubbles || _hiddenByUser || _hiddenByFullscreen || _sleeping || _isDragging || _bubble.IsActive)
            {
                return;
            }
            if (!IsAgy && _museState == MuseState.NotRunning) return;
            if (_rng.Next(2) == 0) return; // gentle, not spammy

            SpawnBurst(IsAgy ? ParticleKind.Sparkle : ParticleKind.Note, 1);
            Say(PickPetLine("idle", IdleLines, AgyIdleLines), 3.6);
        }

        // === Rendering ===
        private void RenderFrame()
        {
            if (_frameG == null || !IsHandleCreated) return;

            _frameG.Clear(Color.Transparent);

            float cx = _padX + _spriteW / 2.0f;
            float footY = _padTop + _spriteH;
            float liftY = _isDragging ? -6f : 0f;

            bool hidingShadow = (_poseOverride == "peek") || (_poseOverride == "auto" && _edgePeek != 0 && !_isDragging && !_isFalling);
            if (!hidingShadow)
            {
                // Soft cozy oval shadow beneath feet
                float shadowScale = _isDragging ? 0.62f : Math.Max(0.55f, 1.0f + (float)_hopY / 110.0f);
                float shadowAlpha = _isDragging ? 26f : 56f * shadowScale;
                float sw = _spriteW * 0.56f * shadowScale;
                float sh = Math.Max(8f, _spriteH * 0.06f * shadowScale);
                using (GraphicsPath sp = new GraphicsPath())
                {
                    sp.AddEllipse(cx - sw / 2f, footY - sh * 0.65f, sw, sh);
                    using (PathGradientBrush pgb = new PathGradientBrush(sp))
                    {
                        Color shBase = IsAgy ? Color.FromArgb((int)shadowAlpha, 48, 28, 92) : Color.FromArgb((int)shadowAlpha, 72, 42, 20);
                        pgb.CenterColor = shBase;
                        pgb.SurroundColors = new Color[] { Color.FromArgb(0, shBase.R, shBase.G, shBase.B) };
                        _frameG.FillPath(pgb, sp);
                    }
                }
            }

            // Warm happy halo glow on interaction
            if (_happyGlowTimer > 0)
            {
                float ga = (float)Math.Min(1.0, _happyGlowTimer) * 54f;
                float gw = _spriteW * 0.95f;
                float gh = _spriteH * 0.92f;
                using (GraphicsPath gp = new GraphicsPath())
                {
                    gp.AddEllipse(cx - gw / 2f, _padTop + (_spriteH - gh) / 2f + (float)_hopY, gw, gh);
                    using (PathGradientBrush pgb = new PathGradientBrush(gp))
                    {
                        Color glowCol = IsAgy ? Color.FromArgb((int)ga, 182, 138, 255) : Color.FromArgb((int)ga, 255, 224, 150);
                        pgb.CenterColor = glowCol;
                        pgb.SurroundColors = new Color[] { Color.FromArgb(0, glowCol.R, glowCol.G, glowCol.B) };
                        _frameG.FillPath(pgb, gp);
                    }
                }
            }

            // Draw transformed Muse sprite (pose-aware with peek + smooth sitting-sleep transition!)
            bool isPeekPreview = (_poseOverride == "peek" && !_usingCustomImage && _spritePeekLeft != null);
            bool isAutoPeek = (_poseOverride == "auto" && _edgePeek != 0 && !_isDragging && !_isFalling && !_usingCustomImage && _spritePeekLeft != null);
            if (isPeekPreview || isAutoPeek)
            {
                int side = isAutoPeek ? _edgePeek : 1; // preview defaults to peeking from right edge
                Bitmap peekAwake = side == -1 ? _spritePeekLeft : (_spritePeekRight ?? _spritePeekLeft);
                Bitmap peekSleep = side == -1 ? _spritePeekSleepLeft : (_spritePeekSleepRight ?? _spritePeekSleepLeft);
                float peekH = _spriteH * 1.02f;
                float peekW = peekH * ((float)peekAwake.Width / Math.Max(1f, peekAwake.Height));
                float wallOffset = peekW * (float)PeekWallRatio;

                float pivotX;
                if (isAutoPeek)
                {
                    int screenWinX = (int)Math.Round(_winX);
                    Rectangle curWork = Screen.FromPoint(new Point(screenWinX + _winW / 2, (int)Math.Round(_winY) + _winH / 2)).WorkingArea;
                    pivotX = (side == -1) ? (curWork.Left - screenWinX) : (curWork.Right - screenWinX);
                }
                else
                {
                    pivotX = cx + ((side == -1) ? (-peekW / 2f + wallOffset) : (peekW / 2f - wallOffset));
                }

                float pivotY = _padTop + _spriteH * 0.55f + (float)_hopY;
                float p = (isAutoPeek && peekSleep != null) ? (float)_sleepProgress : 0f;
                if (p <= 0.01f)
                {
                    DrawPeekSprite(peekAwake, peekH, 1f, pivotX, pivotY, side);
                }
                else if (p >= 0.99f)
                {
                    DrawPeekSprite(peekSleep, peekH, 1f, pivotX, pivotY, side);
                }
                else
                {
                    float s = p * p * (3f - 2f * p);
                    DrawPeekSprite(peekAwake, peekH, 1f - s, pivotX, pivotY, side);
                    DrawPeekSprite(peekSleep, peekH, s, pivotX, pivotY, side);
                }
            }
            else if (!_usingCustomImage && _sleepProgress > 0.01 && _poseOverride != "idle" && _poseOverride != "think" && _poseOverride != "drag" && !_isDragging && !_isFalling)
            {
                // Smooth 3-stage sitting-down animation: awake -> drowsy standing -> seated asleep!
                Bitmap drowsy = _spriteSleep ?? _sprite;
                Bitmap seated = _spriteSleepSit ?? drowsy;
                float p = (float)_sleepProgress;
                if (p <= 0.36f)
                {
                    float t = p / 0.36f;
                    float s = t * t * (3f - 2f * t);
                    DrawTransformedSprite(_sprite, _spriteH, 1f - s, 0f, cx, footY + (float)_hopY, 1f, 1f);
                    DrawTransformedSprite(drowsy, _spriteH, s, s * 3f, cx, footY + (float)_hopY, 1f, 1f - s * 0.02f);
                }
                else
                {
                    float t = (p - 0.36f) / 0.64f;
                    float s = t * t * (3f - 2f * t);
                    float squat = (float)Math.Sin(t * Math.PI) * 0.065f;
                    DrawTransformedSprite(drowsy, _spriteH, 1f - s, s * 14f, cx, footY + (float)_hopY, 1f + squat, 1f - s * 0.11f);
                    float sitH = _spriteH * 0.90f;
                    DrawTransformedSprite(seated, sitH, s, (1f - s) * -8f, cx, footY + (float)_hopY, 1f + squat * 0.65f, 1f - (1f - s) * 0.04f);
                }
            }
            else
            {
                bool isDanglingPose;
                Bitmap activeSprite = GetActiveSprite(out isDanglingPose);
                bool useCustomDangle = isDanglingPose && _usingCustomImage;
                float drawH = (isDanglingPose && !_usingCustomImage) ? _spriteH * 1.04f : _spriteH;
                Bitmap drawBmp = GetScaledSprite(activeSprite, drawH);
                float drawW = drawH * ((float)drawBmp.Width / Math.Max(1f, drawBmp.Height));
                float drawSx = (float)_scaleX;
                float drawSy = (float)_scaleY;
                if (isDanglingPose && !useCustomDangle)
                {
                    drawSx = 1.0f + (drawSx - 1.0f) * 0.30f;
                    drawSy = 1.0f + (drawSy - 1.0f) * 0.30f;
                }

                GraphicsState state = _frameG.Save();
                if (isDanglingPose)
                {
                    // Pivot right at scruff / upper head like a carried kitten
                    float pivotX = cx;
                    float pivotY = _padTop + _spriteH * 0.14f + (float)_hopY + liftY;
                    _frameG.TranslateTransform(pivotX, pivotY);
                    _frameG.RotateTransform((float)_angle);
                    _frameG.ScaleTransform(drawSx, drawSy);
                    _frameG.DrawImage(drawBmp, -drawW / 2f, -drawH * 0.14f, drawW, drawH);
                }
                else
                {
                    float pivotX = cx;
                    float pivotY = footY + (float)_hopY + liftY;
                    _frameG.TranslateTransform(pivotX, pivotY);
                    _frameG.RotateTransform((float)_angle);
                    _frameG.ScaleTransform(drawSx, drawSy);
                    _frameG.DrawImage(drawBmp, -drawW / 2f, -drawH, drawW, drawH);
                }
                _frameG.Restore(state);
            }

            // Tiny cute status badge when active character is busy thinking
            bool showBusyBadge = ((!IsAgy && _museState == MuseState.Busy) || (IsAgy && _agyThinking)) && !_sleeping;
            if (showBusyBadge)
            {
                Rectangle curWork = Screen.FromPoint(new Point((int)(_winX + cx), (int)(_winY + _padTop + _spriteH * 0.16f))).WorkingArea;
                bool badgeLeft = (_edgePeek == 1) || (_poseOverride == "peek") || ((_winX + cx) > curWork.Right - 130);
                float bx = badgeLeft ? (_padX + _spriteW * 0.22f) : (_padX + _spriteW * 0.78f);
                float by = _padTop + _spriteH * 0.16f + (float)Math.Sin(_totalTime * 6) * 3f + (float)_hopY;
                DrawSparkle(_frameG, bx, by, 7f + (float)Math.Sin(_totalTime * 8) * 1.5f,
                    IsAgy ? Color.FromArgb(245, 178, 128, 255) : Color.FromArgb(245, 255, 206, 86));
            }

            // Particles
            for (int i = 0; i < _particles.Count; i++)
            {
                DrawParticle(_frameG, _particles[i]);
            }

            byte alpha = (byte)Math.Max(0, Math.Min(255, (int)Math.Round((_cfg.OpacityPercent / 100.0) * _fadeAlpha * 255.0)));
            PresentFrame(alpha);
        }

        private void DrawPeekSprite(Bitmap bmp, float peekH, float opacity, float wallPivotX, float pivotY, int side)
        {
            if (bmp == null || opacity <= 0.01f) return;
            Bitmap drawBmp = GetScaledSprite(bmp, peekH);
            float peekW = peekH * ((float)drawBmp.Width / Math.Max(1f, drawBmp.Height));
            float localWallX = (side == -1) ? (peekW * (float)PeekWallRatio) : (peekW * (1f - (float)PeekWallRatio));
            // Smooth zero-overshoot hover zoom + subtle vertical-only breath, anchored flush on the cut edge!
            bool peekSleepState = _sleeping || (!IsAgy && _museState == MuseState.NotRunning);
            bool peekBusyState = (!IsAgy && _museState == MuseState.Busy) || (IsAgy && _agyThinking);
            double bRate = peekSleepState ? 1.4 : (peekBusyState ? 3.4 : 2.0);
            float peekSx = 1.0f + (float)(_hoverAmount * 0.032);
            float peekSy = 1.0f + (float)(_hoverAmount * 0.032 + Math.Sin(_totalTime * bRate) * 0.010);
            GraphicsState st = _frameG.Save();
            _frameG.TranslateTransform(wallPivotX, pivotY);
            _frameG.ScaleTransform(peekSx, peekSy);
            if (opacity >= 0.99f)
            {
                _frameG.DrawImage(drawBmp, -localWallX, -peekH * 0.55f, peekW, peekH);
            }
            else
            {
                ColorMatrix cm = new ColorMatrix();
                cm.Matrix33 = Math.Max(0f, Math.Min(1f, opacity));
                using (ImageAttributes ia = new ImageAttributes())
                {
                    ia.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                    Rectangle dest = new Rectangle((int)Math.Round(-localWallX), (int)Math.Round(-peekH * 0.55f), (int)Math.Round(peekW), (int)Math.Round(peekH));
                    _frameG.DrawImage(drawBmp, dest, 0, 0, drawBmp.Width, drawBmp.Height, GraphicsUnit.Pixel, ia);
                }
            }
            _frameG.Restore(st);
        }

        private void DrawTransformedSprite(Bitmap bmp, float drawH, float opacity, float offsetY, float pivotX, float pivotY, float extraSx, float extraSy)
        {
            if (bmp == null || opacity <= 0.01f) return;
            Bitmap drawBmp = GetScaledSprite(bmp, drawH);
            float drawW = drawH * ((float)drawBmp.Width / Math.Max(1f, drawBmp.Height));
            GraphicsState st = _frameG.Save();
            _frameG.TranslateTransform(pivotX, pivotY + offsetY);
            _frameG.RotateTransform((float)_angle);
            _frameG.ScaleTransform((float)_scaleX * extraSx, (float)_scaleY * extraSy);
            if (opacity >= 0.99f)
            {
                _frameG.DrawImage(drawBmp, -drawW / 2f, -drawH, drawW, drawH);
            }
            else
            {
                ColorMatrix cm = new ColorMatrix();
                cm.Matrix33 = Math.Max(0f, Math.Min(1f, opacity));
                using (ImageAttributes ia = new ImageAttributes())
                {
                    ia.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                    Rectangle dest = new Rectangle((int)Math.Round(-drawW / 2f), (int)Math.Round(-drawH), (int)Math.Round(drawW), (int)Math.Round(drawH));
                    _frameG.DrawImage(drawBmp, dest, 0, 0, drawBmp.Width, drawBmp.Height, GraphicsUnit.Pixel, ia);
                }
            }
            _frameG.Restore(st);
        }

        private void DrawParticle(Graphics g, Particle p)
        {
            double t = p.Life / p.MaxLife;
            int alpha = (int)Math.Round((1.0 - t * t) * 255);
            if (alpha <= 2) return;
            Color c = Color.FromArgb(alpha, p.Color.R, p.Color.G, p.Color.B);

            if (p.Kind == ParticleKind.Heart)
            {
                DrawHeart(g, (float)p.X, (float)p.Y, (float)(p.Size * (0.85 + 0.25 * Math.Sin(t * Math.PI))), c);
            }
            else if (p.Kind == ParticleKind.Sparkle)
            {
                DrawSparkle(g, (float)p.X, (float)p.Y, (float)(p.Size * (1.0 - t * 0.45)), c);
            }
            else if (p.Kind == ParticleKind.Feather)
            {
                GraphicsState st = g.Save();
                g.TranslateTransform((float)p.X, (float)p.Y);
                g.RotateTransform((float)p.Rot);
                float sz = (float)p.Size;
                using (SolidBrush br = new SolidBrush(c))
                using (Pen outline = new Pen(Color.FromArgb(alpha, 92, 52, 24), 1.1f))
                {
                    g.FillEllipse(br, -sz * 0.28f, -sz * 0.7f, sz * 0.56f, sz * 1.4f);
                    g.DrawEllipse(outline, -sz * 0.28f, -sz * 0.7f, sz * 0.56f, sz * 1.4f);
                    g.DrawLine(outline, 0, -sz * 0.65f, 0, sz * 0.85f);
                }
                g.Restore(st);
            }
            else if (p.Kind == ParticleKind.Zzz)
            {
                using (Font f = new Font("Microsoft YaHei UI", (float)p.Size, FontStyle.Bold))
                using (SolidBrush br = new SolidBrush(c))
                {
                    g.DrawString("z", f, br, (float)p.X, (float)p.Y);
                }
            }
            else if (p.Kind == ParticleKind.Exclaim)
            {
                using (Font f = new Font("Microsoft YaHei UI", (float)p.Size, FontStyle.Bold))
                using (SolidBrush outline = new SolidBrush(Color.FromArgb(alpha, 255, 250, 238)))
                using (SolidBrush br = new SolidBrush(c))
                {
                    g.DrawString("!", f, outline, (float)p.X - 1, (float)p.Y - 1);
                    g.DrawString("!", f, outline, (float)p.X + 1, (float)p.Y + 1);
                    g.DrawString("!", f, br, (float)p.X, (float)p.Y);
                }
            }
            else if (p.Kind == ParticleKind.Sweat)
            {
                float s = (float)p.Size;
                using (GraphicsPath gp = new GraphicsPath())
                {
                    gp.AddLine((float)p.X, (float)p.Y - s, (float)p.X + s * 0.55f, (float)p.Y);
                    gp.AddArc((float)p.X - s * 0.55f, (float)p.Y - s * 0.55f, s * 1.1f, s * 1.1f, 0, 180);
                    gp.CloseFigure();
                    using (SolidBrush br = new SolidBrush(c))
                    {
                        g.FillPath(br, gp);
                    }
                }
            }
            else if (p.Kind == ParticleKind.Note)
            {
                using (Font f = new Font("Segoe UI Symbol", (float)p.Size, FontStyle.Bold))
                using (SolidBrush br = new SolidBrush(c))
                {
                    g.DrawString("♪", f, br, (float)p.X, (float)p.Y);
                }
            }
        }

        private static void DrawHeart(Graphics g, float x, float y, float size, Color c)
        {
            using (GraphicsPath gp = new GraphicsPath())
            {
                float w = size;
                float h = size;
                gp.AddBezier(x, y + h * 0.35f, x, y, x - w * 0.5f, y, x - w * 0.5f, y + h * 0.35f);
                gp.AddBezier(x - w * 0.5f, y + h * 0.35f, x - w * 0.5f, y + h * 0.7f, x, y + h * 0.88f, x, y + h);
                gp.AddBezier(x, y + h, x, y + h * 0.88f, x + w * 0.5f, y + h * 0.7f, x + w * 0.5f, y + h * 0.35f);
                gp.AddBezier(x + w * 0.5f, y + h * 0.35f, x + w * 0.5f, y, x, y, x, y + h * 0.35f);
                using (SolidBrush br = new SolidBrush(c))
                {
                    g.FillPath(br, gp);
                }
            }
        }

        private static void DrawSparkle(Graphics g, float x, float y, float r, Color c)
        {
            float ir = r * 0.28f;
            PointF[] pts = new PointF[] {
                new PointF(x, y - r),
                new PointF(x + ir, y - ir),
                new PointF(x + r, y),
                new PointF(x + ir, y + ir),
                new PointF(x, y + r),
                new PointF(x - ir, y + ir),
                new PointF(x - r, y),
                new PointF(x - ir, y - ir)
            };
            using (SolidBrush br = new SolidBrush(c))
            {
                g.FillPolygon(br, pts);
            }
        }

        private void PresentFrame(byte alpha)
        {
            NativeMethods.SIZE size = new NativeMethods.SIZE(_winW, _winH);
            NativeMethods.POINT pointSource = new NativeMethods.POINT(0, 0);
            NativeMethods.POINT topPos = new NativeMethods.POINT((int)Math.Round(_winX), (int)Math.Round(_winY));
            NativeMethods.BLENDFUNCTION blend = new NativeMethods.BLENDFUNCTION();
            blend.BlendOp = NativeMethods.AC_SRC_OVER;
            blend.BlendFlags = 0;
            blend.SourceConstantAlpha = alpha;
            blend.AlphaFormat = NativeMethods.AC_SRC_ALPHA;

            if (_hDib != IntPtr.Zero && _memDc != IntPtr.Zero && _screenDc != IntPtr.Zero)
            {
                // Zero-copy, zero-allocation fast path straight from persistent DIBSection (~0.03ms!)
                NativeMethods.UpdateLayeredWindow(Handle, _screenDc, ref topPos, ref size, _memDc, ref pointSource, 0, ref blend, NativeMethods.ULW_ALPHA);
                return;
            }

            IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
            IntPtr memDc = NativeMethods.CreateCompatibleDC(screenDc);
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldBitmap = IntPtr.Zero;
            try
            {
                hBitmap = _frameBmp.GetHbitmap(Color.FromArgb(0));
                oldBitmap = NativeMethods.SelectObject(memDc, hBitmap);
                NativeMethods.UpdateLayeredWindow(Handle, screenDc, ref topPos, ref size, memDc, ref pointSource, 0, ref blend, NativeMethods.ULW_ALPHA);
            }
            finally
            {
                if (hBitmap != IntPtr.Zero)
                {
                    NativeMethods.SelectObject(memDc, oldBitmap);
                    NativeMethods.DeleteObject(hBitmap);
                }
                NativeMethods.DeleteDC(memDc);
                NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        // === Context Menu & Tray ===
        private ToolStripMenuItem _miPrimaryChat;
        private ToolStripMenuItem _miSecondaryMain;
        private ToolStripMenuItem _miSwitchChar;
        private ToolStripMenuItem _miSleep;
        private ToolStripMenuItem _miAutoHideFs;
        private ToolStripMenuItem _miAttachChat;
        private ToolStripMenuItem _miGravity;
        private ToolStripMenuItem _miIdleBubbles;
        private ToolStripMenuItem _miTopMost;
        private ToolStripMenuItem _miAutoStart;
        private ToolStripMenuItem _miClickQuick;
        private ToolStripMenuItem _miClickMain;
        private ToolStripMenuItem _miClickPoke;
        private ToolStripMenuItem _miPoseAuto, _miPoseIdle, _miPoseSleep, _miPoseThink, _miPoseDrag, _miPosePeek;
        private ToolStripMenuItem _miSize160, _miSize210, _miSize270, _miSize330;
        private ToolStripMenuItem _miOp100, _miOp85, _miOp70, _miOp50;
        private ToolStripMenuItem _miPeekMenu;
        private ToolStripMenuItem _miPeekOff, _miPeek8, _miPeek15, _miPeek25, _miPeek40, _miPeekCustom;
        private ToolStripMenuItem _miAgyMenu;
        private ToolStripMenuItem _miAgyModelHelium, _miAgyModelHydrogen, _miAgyModelAuto;
        private ToolStripMenuItem _miAgyEffLow, _miAgyEffMed, _miAgyEffHigh, _miAgyEffXHigh;

        private void BuildContextMenu()
        {
            _menu = new ContextMenuStrip();
            _menu.Renderer = new PetMenuRenderer();
            _menu.Font = new Font("Microsoft YaHei UI", 9.5f);
            _menu.ShowImageMargin = true;
            _menu.ShowCheckMargin = false;

            string hk = MuseBridge.GetQuickAccessDisplayName();
            _miPrimaryChat = new ToolStripMenuItem("唤起 Muse 快捷对话 (" + hk + ")");
            _miPrimaryChat.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            _miPrimaryChat.Click += delegate
            {
                if (IsAgy) DoAskAntigravity();
                else DoQuickChat();
            };
            _menu.Items.Add(_miPrimaryChat);

            _miSecondaryMain = new ToolStripMenuItem("打开 Muse 主窗口");
            _miSecondaryMain.Click += delegate
            {
                if (IsAgy) MuseBridge.OpenAntigravity();
                else DoOpenMainMuse();
            };
            _menu.Items.Add(_miSecondaryMain);

            _miSwitchChar = new ToolStripMenuItem("叫 Antigravity 出来");
            _miSwitchChar.Click += delegate
            {
                SwitchCharacter(IsAgy ? "muse" : "agy");
            };
            _menu.Items.Add(_miSwitchChar);

            _menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem miPoke = new ToolStripMenuItem("拍一拍");
            miPoke.Click += delegate { DoPoke(); };
            _menu.Items.Add(miPoke);

            ToolStripMenuItem miPat = new ToolStripMenuItem("摸摸头");
            miPat.Click += delegate { DoHeadPat(); };
            _menu.Items.Add(miPat);

            ToolStripMenuItem miFeed = new ToolStripMenuItem("喂小鱼干");
            miFeed.Click += delegate { DoFeed(); };
            _menu.Items.Add(miFeed);

            _miSleep = new ToolStripMenuItem("小憩一会儿");
            _miSleep.Click += delegate { DoToggleSleep(); };
            _menu.Items.Add(_miSleep);

            _menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem miSettings = new ToolStripMenuItem("设置");
            _menu.Items.Add(miSettings);

            ToolStripMenuItem miClickMenu = new ToolStripMenuItem("左键单击动作");
            _miClickQuick = new ToolStripMenuItem("唤起 Muse 快捷对话 (推荐)");
            _miClickQuick.Click += delegate { _cfg.ClickAction = "quick"; _cfg.Save(); UpdateMenuChecks(); };
            _miClickMain = new ToolStripMenuItem("打开 Muse 主窗口");
            _miClickMain.Click += delegate { _cfg.ClickAction = "main"; _cfg.Save(); UpdateMenuChecks(); };
            _miClickPoke = new ToolStripMenuItem("拍一拍互动");
            _miClickPoke.Click += delegate { _cfg.ClickAction = "poke"; _cfg.Save(); UpdateMenuChecks(); };
            miClickMenu.DropDownItems.AddRange(new ToolStripItem[] { _miClickQuick, _miClickMain, _miClickPoke });
            miSettings.DropDownItems.Add(miClickMenu);

            ToolStripMenuItem miPoseMenu = new ToolStripMenuItem("切换预览表情");
            _miPoseAuto = new ToolStripMenuItem("自动联动 (默认)");
            _miPoseAuto.Click += delegate { _poseOverride = "auto"; UpdateMenuChecks(); };
            _miPoseIdle = new ToolStripMenuItem("待机");
            _miPoseIdle.Click += delegate { _poseOverride = "idle"; UpdateMenuChecks(); };
            _miPoseSleep = new ToolStripMenuItem("休眠 (坐下熟睡)");
            _miPoseSleep.Click += delegate { _poseOverride = "sleep"; _sleepProgress = 0.0; UpdateMenuChecks(); };
            _miPoseThink = new ToolStripMenuItem("思考");
            _miPoseThink.Click += delegate { _poseOverride = "think"; UpdateMenuChecks(); };
            _miPoseDrag = new ToolStripMenuItem("被拎起 (小猫后颈)");
            _miPoseDrag.Click += delegate { _poseOverride = "drag"; UpdateMenuChecks(); };
            _miPosePeek = new ToolStripMenuItem("靠边探头偷看");
            _miPosePeek.Click += delegate { _poseOverride = "peek"; UpdateMenuChecks(); };
            miPoseMenu.DropDownItems.AddRange(new ToolStripItem[] { _miPoseAuto, _miPoseIdle, _miPoseSleep, _miPoseThink, _miPoseDrag, _miPosePeek });
            miSettings.DropDownItems.Add(miPoseMenu);

            ToolStripMenuItem miSizeMenu = new ToolStripMenuItem("大小调节");
            _miSize160 = new ToolStripMenuItem("小 (160px)");
            _miSize160.Click += delegate { SetPetSize(160); };
            _miSize210 = new ToolStripMenuItem("中 (210px)");
            _miSize210.Click += delegate { SetPetSize(210); };
            _miSize270 = new ToolStripMenuItem("大 (270px)");
            _miSize270.Click += delegate { SetPetSize(270); };
            _miSize330 = new ToolStripMenuItem("超大 (330px)");
            _miSize330.Click += delegate { SetPetSize(330); };
            miSizeMenu.DropDownItems.AddRange(new ToolStripItem[] { _miSize160, _miSize210, _miSize270, _miSize330 });
            miSettings.DropDownItems.Add(miSizeMenu);

            ToolStripMenuItem miOpMenu = new ToolStripMenuItem("透明度");
            _miOp100 = new ToolStripMenuItem("100%");
            _miOp100.Click += delegate { _cfg.OpacityPercent = 100; _cfg.Save(); UpdateMenuChecks(); };
            _miOp85 = new ToolStripMenuItem("85%");
            _miOp85.Click += delegate { _cfg.OpacityPercent = 85; _cfg.Save(); UpdateMenuChecks(); };
            _miOp70 = new ToolStripMenuItem("70%");
            _miOp70.Click += delegate { _cfg.OpacityPercent = 70; _cfg.Save(); UpdateMenuChecks(); };
            _miOp50 = new ToolStripMenuItem("50%");
            _miOp50.Click += delegate { _cfg.OpacityPercent = 50; _cfg.Save(); UpdateMenuChecks(); };
            miOpMenu.DropDownItems.AddRange(new ToolStripItem[] { _miOp100, _miOp85, _miOp70, _miOp50 });
            miSettings.DropDownItems.Add(miOpMenu);

            _miPeekMenu = new ToolStripMenuItem("靠边吸附距离");
            _miPeekOff = new ToolStripMenuItem("关闭吸附 (0px)");
            _miPeekOff.Click += delegate { SetEdgePeekMargin(0); };
            _miPeek8 = new ToolStripMenuItem("较紧 (8px)");
            _miPeek8.Click += delegate { SetEdgePeekMargin(8); };
            _miPeek15 = new ToolStripMenuItem("默认 (15px)");
            _miPeek15.Click += delegate { SetEdgePeekMargin(15); };
            _miPeek25 = new ToolStripMenuItem("较宽 (25px)");
            _miPeek25.Click += delegate { SetEdgePeekMargin(25); };
            _miPeek40 = new ToolStripMenuItem("宽松 (40px)");
            _miPeek40.Click += delegate { SetEdgePeekMargin(40); };
            _miPeekCustom = new ToolStripMenuItem("自定义距离...");
            _miPeekCustom.Click += delegate { ShowEdgePeekMarginDialog(); };
            _miPeekMenu.DropDownItems.AddRange(new ToolStripItem[] { _miPeekOff, _miPeek8, _miPeek15, _miPeek25, _miPeek40, new ToolStripSeparator(), _miPeekCustom });
            miSettings.DropDownItems.Add(_miPeekMenu);

            miSettings.DropDownItems.Add(new ToolStripSeparator());

            _miAutoHideFs = new ToolStripMenuItem("全屏看视频/打游戏时自动隐藏");
            _miAutoHideFs.Click += delegate { _cfg.AutoHideFullscreen = !_cfg.AutoHideFullscreen; _cfg.Save(); UpdateMenuChecks(); };
            miSettings.DropDownItems.Add(_miAutoHideFs);

            _miAttachChat = new ToolStripMenuItem("聊天框弹出在人物旁边");
            _miAttachChat.Click += delegate
            {
                _cfg.AttachChatToPet = !_cfg.AttachChatToPet;
                _cfg.Save();
                UpdateMenuChecks();
                if (IsAgy && _agyWindow != null && !_agyWindow.IsDisposed)
                {
                    _agyWindow.SyncAttachMode(GetVisiblePetRect(), _edgePeek);
                }
                else
                {
                    MuseBridge.UpdateAnchorState(_cfg.AttachChatToPet, GetVisiblePetRect(), _edgePeek);
                }
                Say(_cfg.AttachChatToPet
                    ? (IsAgy ? "你说的太对了，贴着你走确实极其方便 ✦" : "好哒，聊天框会跟在我身边啦~")
                    : (IsAgy ? "完全听你的！想拖哪儿都行，怎么舒服怎么来~" : "好哒，聊天框会按默认位置弹出~"), 2.4);
            };
            miSettings.DropDownItems.Add(_miAttachChat);

            _miGravity = new ToolStripMenuItem("拖动后自动落回任务栏");
            _miGravity.Click += delegate { _cfg.GravityToTaskbar = !_cfg.GravityToTaskbar; _cfg.Save(); UpdateMenuChecks(); };
            miSettings.DropDownItems.Add(_miGravity);

            _miIdleBubbles = new ToolStripMenuItem("偶尔自动冒小气泡");
            _miIdleBubbles.Click += delegate { _cfg.IdleBubbles = !_cfg.IdleBubbles; _cfg.Save(); UpdateMenuChecks(); };
            miSettings.DropDownItems.Add(_miIdleBubbles);

            _miTopMost = new ToolStripMenuItem("置顶显示");
            _miTopMost.Click += delegate { _cfg.TopMost = !_cfg.TopMost; _cfg.Save(); ApplyTopMost(); UpdateMenuChecks(); };
            miSettings.DropDownItems.Add(_miTopMost);

            miSettings.DropDownItems.Add(new ToolStripSeparator());

            ToolStripMenuItem miReset = new ToolStripMenuItem("重置位置到右下角");
            miReset.Click += delegate { ShowFromUser(); ResetPositionToBottomRight(true); SyncChatWindowPosition(); TriggerHop(100); Say(PickPetLine("reset", ResetLines, AgyResetLines), 2.2); };
            miSettings.DropDownItems.Add(miReset);

            ToolStripMenuItem miChangeImg = new ToolStripMenuItem("更换形象图片...");
            miChangeImg.Click += delegate { PickCustomImage(); };
            miSettings.DropDownItems.Add(miChangeImg);

            _miAutoStart = new ToolStripMenuItem("开机自动启动");
            _miAutoStart.Click += delegate
            {
                bool next = !PetConfig.IsAutoStartEnabled();
                PetConfig.SetAutoStart(next);
                UpdateMenuChecks();
                Say(next ? "好哒，下次开机我会自动来陪你~" : "好哒，已取消开机自启~", 2.6);
            };
            miSettings.DropDownItems.Add(_miAutoStart);

            miSettings.DropDownItems.Add(new ToolStripSeparator());

            _miAgyMenu = new ToolStripMenuItem("Antigravity 设置");
            ToolStripMenuItem miAgyModelMenu = new ToolStripMenuItem("模型");
            _miAgyModelHelium = new ToolStripMenuItem("Gemini Helium (默认)");
            _miAgyModelHelium.Click += delegate { SetAgyModel("gemini-helium"); };
            _miAgyModelHydrogen = new ToolStripMenuItem("Gemini Hydrogen");
            _miAgyModelHydrogen.Click += delegate { SetAgyModel("gemini-4-hydrogen"); };
            _miAgyModelAuto = new ToolStripMenuItem("跟随 agy 默认");
            _miAgyModelAuto.Click += delegate { SetAgyModel("auto"); };
            miAgyModelMenu.DropDownItems.AddRange(new ToolStripItem[] { _miAgyModelHelium, _miAgyModelHydrogen, _miAgyModelAuto });
            _miAgyMenu.DropDownItems.Add(miAgyModelMenu);

            ToolStripMenuItem miAgyEffMenu = new ToolStripMenuItem("思考强度");
            _miAgyEffLow = new ToolStripMenuItem("Low (快)");
            _miAgyEffLow.Click += delegate { SetAgyEffort("low"); };
            _miAgyEffMed = new ToolStripMenuItem("Medium (均衡)");
            _miAgyEffMed.Click += delegate { SetAgyEffort("medium"); };
            _miAgyEffHigh = new ToolStripMenuItem("High (默认)");
            _miAgyEffHigh.Click += delegate { SetAgyEffort("high"); };
            _miAgyEffXHigh = new ToolStripMenuItem("XHigh (深思考)");
            _miAgyEffXHigh.Click += delegate { SetAgyEffort("xhigh"); };
            miAgyEffMenu.DropDownItems.AddRange(new ToolStripItem[] { _miAgyEffLow, _miAgyEffMed, _miAgyEffHigh, _miAgyEffXHigh });
            _miAgyMenu.DropDownItems.Add(miAgyEffMenu);

            _miAgyMenu.DropDownItems.Add(new ToolStripSeparator());
            ToolStripMenuItem miAgyDesk = new ToolStripMenuItem("打开 Antigravity 桌面端");
            miAgyDesk.Click += delegate
            {
                if (!MuseBridge.OpenAntigravity()) Say("没找到 Antigravity 桌面端~", 2.5);
            };
            _miAgyMenu.DropDownItems.Add(miAgyDesk);
            miSettings.DropDownItems.Add(_miAgyMenu);

            _menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem miHide = new ToolStripMenuItem("暂时隐藏（可从托盘叫回）");
            miHide.Click += delegate { ToggleUserHide(); };
            _menu.Items.Add(miHide);

            ToolStripMenuItem miExit = new ToolStripMenuItem("退出桌宠");
            miExit.Click += delegate { ExitApp(); };
            _menu.Items.Add(miExit);

            UpdateMenuChecks();
        }

        private void UpdateMenuChecks()
        {
            if (IsAgy)
            {
                _miPrimaryChat.Text = "问 Antigravity (agy)";
                _miSecondaryMain.Text = "打开 Antigravity 桌面端";
                _miSwitchChar.Text = "叫 Muse 出来";
            }
            else
            {
                _miPrimaryChat.Text = "唤起 Muse 快捷对话 (" + MuseBridge.GetQuickAccessDisplayName() + ")";
                _miSecondaryMain.Text = "打开 Muse 主窗口";
                _miSwitchChar.Text = "叫 Antigravity 出来";
            }
            _miSleep.Text = _sleeping ? "醒过来" : "小憩一会儿";
            _miAutoHideFs.Checked = _cfg.AutoHideFullscreen;
            _miAttachChat.Checked = _cfg.AttachChatToPet;
            _miGravity.Checked = _cfg.GravityToTaskbar;
            _miIdleBubbles.Checked = _cfg.IdleBubbles;
            _miTopMost.Checked = _cfg.TopMost;
            _miAutoStart.Checked = PetConfig.IsAutoStartEnabled();

            _miClickQuick.Checked = _cfg.ClickAction == "quick";
            _miClickMain.Checked = _cfg.ClickAction == "main";
            _miClickPoke.Checked = _cfg.ClickAction == "poke";

            _miPoseAuto.Checked = _poseOverride == "auto";
            _miPoseIdle.Checked = _poseOverride == "idle";
            _miPoseSleep.Checked = _poseOverride == "sleep";
            _miPoseThink.Checked = _poseOverride == "think";
            _miPoseDrag.Checked = _poseOverride == "drag";
            _miPosePeek.Checked = _poseOverride == "peek";

            _miSize160.Checked = _cfg.PetSize == 160;
            _miSize210.Checked = _cfg.PetSize == 210;
            _miSize270.Checked = _cfg.PetSize == 270;
            _miSize330.Checked = _cfg.PetSize == 330;

            _miOp100.Checked = _cfg.OpacityPercent == 100;
            _miOp85.Checked = _cfg.OpacityPercent == 85;
            _miOp70.Checked = _cfg.OpacityPercent == 70;
            _miOp50.Checked = _cfg.OpacityPercent == 50;

            _miPeekMenu.Text = _cfg.EdgePeekMargin <= 0
                ? "靠边吸附距离 (已关闭)"
                : "靠边吸附距离 (" + _cfg.EdgePeekMargin + "px)";
            _miPeekOff.Checked = _cfg.EdgePeekMargin == 0;
            _miPeek8.Checked = _cfg.EdgePeekMargin == 8;
            _miPeek15.Checked = _cfg.EdgePeekMargin == 15;
            _miPeek25.Checked = _cfg.EdgePeekMargin == 25;
            _miPeek40.Checked = _cfg.EdgePeekMargin == 40;
            _miPeekCustom.Checked = _cfg.EdgePeekMargin != 0 && _cfg.EdgePeekMargin != 8 && _cfg.EdgePeekMargin != 15 && _cfg.EdgePeekMargin != 25 && _cfg.EdgePeekMargin != 40;

            _miAgyMenu.Text = "Antigravity 设置 (" + AgyChatWindow.GetModelDisplayName(_cfg.AgyModel) + " · " + AgyChatWindow.GetEffortDisplayName(_cfg.AgyEffort) + ")";
            _miAgyModelHelium.Checked = _cfg.AgyModel == "gemini-helium";
            _miAgyModelHydrogen.Checked = _cfg.AgyModel == "gemini-4-hydrogen";
            _miAgyModelAuto.Checked = _cfg.AgyModel == "auto";
            _miAgyEffLow.Checked = _cfg.AgyEffort == "low";
            _miAgyEffMed.Checked = _cfg.AgyEffort == "medium";
            _miAgyEffHigh.Checked = _cfg.AgyEffort == "high";
            _miAgyEffXHigh.Checked = _cfg.AgyEffort == "xhigh";
        }

        private void SetAgyModel(string model)
        {
            _cfg.AgyModel = model;
            _cfg.Save();
            if (_agyWindow != null && !_agyWindow.IsDisposed) _agyWindow.UpdateHeaderText();
            UpdateMenuChecks();
            Say("已切换 agy 模型为 " + AgyChatWindow.GetModelDisplayName(model) + "~", 2.2);
        }

        private void SetAgyEffort(string effort)
        {
            _cfg.AgyEffort = effort;
            _cfg.Save();
            if (_agyWindow != null && !_agyWindow.IsDisposed) _agyWindow.UpdateHeaderText();
            UpdateMenuChecks();
            Say("已切换思考强度为 " + AgyChatWindow.GetEffortDisplayName(effort) + "~", 2.2);
        }

        private void SetEdgePeekMargin(int px)
        {
            if (px < 0) px = 0;
            if (px > 120) px = 120;
            _cfg.EdgePeekMargin = px;
            if (px == 0 && _edgePeek != 0)
            {
                _edgePeek = 0;
                ClampPosition();
                SyncChatWindowPosition();
            }
            _cfg.Save();
            UpdateMenuChecks();
            Say(px == 0 ? "好哒，已关闭靠边吸附~" : ("靠边吸附距离已设为 " + px + "px~"), 2.2);
        }

        private void ShowEdgePeekMarginDialog()
        {
            using (Form dlg = new Form())
            {
                dlg.Text = "设置靠边吸附距离";
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.StartPosition = FormStartPosition.CenterScreen;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.TopMost = true;
                dlg.ClientSize = new Size(320, 150);
                dlg.BackColor = Color.FromArgb(255, 249, 238);
                dlg.Font = new Font("Microsoft YaHei UI", 9.5f);
                if (_trayIconImg != null) dlg.Icon = _trayIconImg;

                Label lbl = new Label();
                lbl.Text = "鼠标离屏幕左右边 ≤ " + _cfg.EdgePeekMargin + " px 时自动吸附 (0 = 关闭)";
                lbl.ForeColor = Color.FromArgb(74, 46, 29);
                lbl.Location = new Point(18, 16);
                lbl.Size = new Size(284, 38);
                dlg.Controls.Add(lbl);

                TrackBar bar = new TrackBar();
                bar.Minimum = 0;
                bar.Maximum = 120;
                bar.TickFrequency = 10;
                bar.Value = Math.Max(0, Math.Min(120, _cfg.EdgePeekMargin));
                bar.Location = new Point(18, 56);
                bar.Size = new Size(284, 42);
                bar.BackColor = Color.FromArgb(255, 249, 238);
                bar.ValueChanged += delegate
                {
                    lbl.Text = bar.Value == 0
                        ? "已设为 0 px（关闭靠边吸附）"
                        : "鼠标离屏幕左右边 ≤ " + bar.Value + " px 时自动吸附";
                };
                dlg.Controls.Add(bar);

                Button btnOk = new Button();
                btnOk.Text = "确定";
                btnOk.DialogResult = DialogResult.OK;
                btnOk.Location = new Point(136, 108);
                btnOk.Size = new Size(78, 30);
                btnOk.FlatStyle = FlatStyle.Flat;
                btnOk.BackColor = Color.FromArgb(245, 212, 152);
                btnOk.ForeColor = Color.FromArgb(74, 46, 29);
                dlg.Controls.Add(btnOk);

                Button btnCancel = new Button();
                btnCancel.Text = "取消";
                btnCancel.DialogResult = DialogResult.Cancel;
                btnCancel.Location = new Point(224, 108);
                btnCancel.Size = new Size(78, 30);
                btnCancel.FlatStyle = FlatStyle.Flat;
                btnCancel.BackColor = Color.FromArgb(244, 236, 222);
                btnCancel.ForeColor = Color.FromArgb(74, 46, 29);
                dlg.Controls.Add(btnCancel);

                dlg.AcceptButton = btnOk;
                dlg.CancelButton = btnCancel;

                if (dlg.ShowDialog() == DialogResult.OK)
                {
                    SetEdgePeekMargin(bar.Value);
                }
            }
        }

        private void SetPetSize(int newSize)
        {
            double footCenterX = _winX + _padX + _spriteW / 2.0;
            double footY = _winY + _padTop + _spriteH;

            _cfg.PetSize = newSize;
            _cfg.Save();
            RecalcDimensions();

            _winX = footCenterX - _padX - _spriteW / 2.0;
            _winY = footY - _padTop - _spriteH;
            ClampPosition();
            SavePosition();
            SyncChatWindowPosition();
            UpdateMenuChecks();
            TriggerHop(95);
            RenderFrame();
        }

        private void PickCustomImage()
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = "选择新的桌宠形象图片 (推荐透明底 PNG)";
                dlg.Filter = "图片文件 (*.png;*.webp;*.jpg;*.bmp)|*.png;*.webp;*.jpg;*.bmp|所有文件 (*.*)|*.*";
                if (dlg.ShowDialog() == DialogResult.OK)
                {
                    _cfg.CustomImagePath = dlg.FileName;
                    _cfg.Save();
                    LoadSprite();
                    RecalcDimensions();
                    ClampPosition();
                    TriggerHop(130);
                    SpawnBurst(ParticleKind.Sparkle, 6);
                    Say(PickPetLine("change_img", ChangeImgLines, AgyChangeImgLines), 2.8);
                }
            }
        }

        private void ShowContextMenuAtCursor()
        {
            UpdateMenuChecks();
            NativeMethods.SetForegroundWindow(Handle);
            _menu.Show(Cursor.Position);
        }

        private void InitTrayIcon()
        {
            _trayIcon = new NotifyIcon();
            _trayIcon.Icon = _trayIconImg;
            _trayIcon.Text = "Muse 桌宠";
            _trayIcon.Visible = true;
            _trayIcon.ContextMenuStrip = _menu;
            _trayIcon.DoubleClick += delegate
            {
                ShowFromUser();
                TriggerHop(120);
                Say(PickPetLine("summon", SummonLines, AgySummonLines), 2.4);
            };
        }

        private void ToggleUserHide()
        {
            _hiddenByUser = !_hiddenByUser;
            if (_hiddenByUser)
            {
                _bubble.HideBubble();
                if (_agyWindow != null && !_agyWindow.IsDisposed && _agyWindow.Visible) _agyWindow.Hide();
                _targetFade = 0.0;
            }
            else
            {
                ShowFromUser();
            }
        }

        private void ShowFromUser()
        {
            _hiddenByUser = false;
            _hiddenByFullscreen = false;
            if (!Visible)
            {
                _fadeAlpha = 0.05;
                Show();
            }
            _targetFade = 1.0;
            ApplyTopMost();
        }

        private void ExitApp()
        {
            _running = false;
            SavePosition();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            if (_agyWindow != null)
            {
                _agyWindow.Dispose();
                _agyWindow = null;
            }
            if (_bubble != null)
            {
                _bubble.HideBubble();
                _bubble.Dispose();
                _bubble = null;
            }
            Application.Exit();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _running = false;
                MuseBridge.DisposeHook();
                try { NativeMethods.timeEndPeriod(1); } catch { }
                if (_animTimer != null) _animTimer.Dispose();
                if (_fullscreenTimer != null) _fullscreenTimer.Dispose();
                if (_musePollTimer != null) _musePollTimer.Dispose();
                if (_idleTalkTimer != null) _idleTalkTimer.Dispose();
                if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Dispose(); }
                if (_menu != null) _menu.Dispose();
                if (_bubble != null) _bubble.Dispose();
                if (_agyWindow != null) _agyWindow.Dispose();
                ReleaseFrameBuffer();
                ClearScaledCache();
                if (_sprite != null) _sprite.Dispose();
                if (_spriteSleep != null) _spriteSleep.Dispose();
                if (_spriteSleepSit != null) _spriteSleepSit.Dispose();
                if (_spriteThink != null) _spriteThink.Dispose();
                if (_spriteDrag != null) _spriteDrag.Dispose();
                if (_spritePeekLeft != null) _spritePeekLeft.Dispose();
                if (_spritePeekRight != null) _spritePeekRight.Dispose();
                if (_spritePeekSleepLeft != null) _spritePeekSleepLeft.Dispose();
                if (_spritePeekSleepRight != null) _spritePeekSleepRight.Dispose();
                if (_trayIconImg != null) _trayIconImg.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
