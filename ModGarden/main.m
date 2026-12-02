#import <UIKit/UIKit.h>
#import <QuartzCore/QuartzCore.h>
#import <UniformTypeIdentifiers/UniformTypeIdentifiers.h>
#import <objc/runtime.h>
#import <ifaddrs.h>
#import <arpa/inet.h>
#import <net/if.h>
#import <sys/socket.h>
#import <netinet/in.h>
#import <unistd.h>
#import "History.m"
#import "UiConfig.m"
#import "AppleTheme.m"
#import "RamMonitor.m"
#import "SaveManager.m"
#import "BugReport.m"
#import "DonateTab.m"

static NSString *sdvAppDisplayName(void) {
    NSString *n = NSBundle.mainBundle.infoDictionary[@"CFBundleDisplayName"];
    return n.length ? n : @"Garden Launcher";
}

// ---- POSIX Network Helpers (iOS / iPadOS 14 - 27+) ----
static NSArray<NSDictionary *> *sdvLocalIPv4Interfaces(void) {
    NSMutableArray *list = [NSMutableArray array];
    struct ifaddrs *addrs = NULL;
    if (getifaddrs(&addrs) != 0 || !addrs) return list;
    for (struct ifaddrs *cur = addrs; cur != NULL; cur = cur->ifa_next) {
        if (!cur->ifa_addr || cur->ifa_addr->sa_family != AF_INET) continue;
        unsigned int flags = cur->ifa_flags;
        if (!(flags & IFF_UP) || (flags & IFF_LOOPBACK)) continue;
        char ipBuf[INET_ADDRSTRLEN] = {0};
        struct sockaddr_in *sin = (struct sockaddr_in *)cur->ifa_addr;
        if (!inet_ntop(AF_INET, &sin->sin_addr, ipBuf, sizeof(ipBuf))) continue;
        NSString *name = [NSString stringWithUTF8String:cur->ifa_name ?: ""];
        NSString *ip = [NSString stringWithUTF8String:ipBuf];
        if ([ip hasPrefix:@"169.254."] || [ip hasPrefix:@"127."]) continue;
        NSString *kind = SDVL(@"Other Network", @"Mạng khác");
        NSInteger order = 2;
        if ([name isEqualToString:@"en0"] || [name hasPrefix:@"en"]) {
            kind = @"Wi-Fi / LAN";
            order = 0;
        } else if ([name hasPrefix:@"utun"] || [name hasPrefix:@"ipsec"] || [name hasPrefix:@"ppp"]) {
            kind = @"VPN / Tailscale / ZeroTier";
            order = 1;
        } else if ([name hasPrefix:@"pdp_ip"]) {
            kind = SDVL(@"Cellular (4G/5G)", @"Di động (4G/5G)");
            order = 3;
        }
        [list addObject:@{@"iface": name, @"ip": ip, @"kind": kind, @"order": @(order)}];
    }
    freeifaddrs(addrs);
    [list sortUsingComparator:^NSComparisonResult(NSDictionary *a, NSDictionary *b) {
        NSComparisonResult r = [a[@"order"] compare:b[@"order"]];
        return r != NSOrderedSame ? r : [a[@"iface"] compare:b[@"iface"]];
    }];
    return list;
}

static NSString *sdvProbeLocalNetwork(void) {
    int fd = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
    if (fd < 0) return SDVL(@"Could not open UDP socket on device.", @"Không mở được UDP socket trên thiết bị.");
    int yes = 1;
    setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &yes, sizeof(yes));
    setsockopt(fd, SOL_SOCKET, SO_BROADCAST, &yes, sizeof(yes));

    struct sockaddr_in bindAddr;
    memset(&bindAddr, 0, sizeof(bindAddr));
    bindAddr.sin_family = AF_INET;
    bindAddr.sin_addr.s_addr = htonl(INADDR_ANY);
    bindAddr.sin_port = htons(0);
    if (bind(fd, (struct sockaddr *)&bindAddr, sizeof(bindAddr)) != 0) {
        int e = errno;
        close(fd);
        return [NSString stringWithFormat:SDVL(@"UDP bind error (errno %d).", @"Lỗi bind UDP (errno %d)."), e];
    }

    struct sockaddr_in dst;
    memset(&dst, 0, sizeof(dst));
    dst.sin_family = AF_INET;
    dst.sin_port = htons(24642);
    dst.sin_addr.s_addr = htonl(INADDR_BROADCAST);
    unsigned char ping[1] = {0};
    ssize_t sent = sendto(fd, ping, 1, 0, (struct sockaddr *)&dst, sizeof(dst));
    int sendErr = (sent < 0) ? errno : 0;

    NSArray<NSDictionary *> *ifaces = sdvLocalIPv4Interfaces();
    for (NSDictionary *info in ifaces) {
        if ([info[@"order"] integerValue] == 0) {
            NSArray *oct = [info[@"ip"] componentsSeparatedByString:@"."];
            if (oct.count == 4) {
                NSString *subBc = [NSString stringWithFormat:@"%@.%@.%@.255", oct[0], oct[1], oct[2]];
                if (inet_pton(AF_INET, subBc.UTF8String, &dst.sin_addr) == 1) {
                    ssize_t s2 = sendto(fd, ping, 1, 0, (struct sockaddr *)&dst, sizeof(dst));
                    if (s2 >= 0) { sent = s2; sendErr = 0; }
                }
            }
            break;
        }
    }
    close(fd);

    if (sent >= 0) {
        return SDVL(@"UDP port 24642 is ready! Tap Allow if iOS prompts for Local Network access.", @"UDP cổng 24642 đã sẵn sàng! Chọn Cho phép (Allow) nếu iOS hỏi quyền Mạng cục bộ.");
    }
    if (sendErr == EHOSTUNREACH || sendErr == EACCES || sendErr == EPERM) {
        return [NSString stringWithFormat:SDVL(@"Local Network blocked by iOS. Enable %@ in Settings → Privacy & Security → Local Network.", @"iOS đang chặn Mạng cục bộ. Bật %@ trong Cài đặt → Quyền riêng tư & Bảo mật → Mạng cục bộ."), sdvAppDisplayName()];
    }
    return [NSString stringWithFormat:SDVL(@"UDP probe completed (code %d). Check Wi-Fi or Tailscale/ZeroTier.", @"Đã kiểm tra UDP (mã %d). Đảm bảo đã bật Wi-Fi hoặc Tailscale/ZeroTier."), sendErr];
}

// ---- Native iOS Rounded Screen Preview for Menu Bar ----
@interface SDVMenuBarPreviewView : UIView
@property(nonatomic, strong) SDVUiConfig *config;
-(void)updateWithConfig:(SDVUiConfig *)cfg;
@end

@implementation SDVMenuBarPreviewView {
    UIView *_island;
    UIView *_clockBox;
    UILabel *_clockLabel;
    UIView *_barContainer;
    NSArray<UIView *> *_pills;
    NSArray<UILabel *> *_pillLabels;
}

-(instancetype)initWithFrame:(CGRect)frame {
    self = [super initWithFrame:frame];
    if (self) {
        self.backgroundColor = rgb(0x4EA354);
        self.layer.cornerRadius = 11.0;
        self.layer.cornerCurve = kCACornerCurveContinuous;
        self.layer.borderWidth = 0.5;
        self.layer.borderColor = kSepColor.CGColor;
        self.clipsToBounds = YES;

        UIView *sky = [UIView new];
        sky.backgroundColor = rgb(0x52B2DE);
        sky.translatesAutoresizingMaskIntoConstraints = NO;
        [self addSubview:sky];
        [NSLayoutConstraint activateConstraints:@[
            [sky.leadingAnchor constraintEqualToAnchor:self.leadingAnchor],
            [sky.trailingAnchor constraintEqualToAnchor:self.trailingAnchor],
            [sky.topAnchor constraintEqualToAnchor:self.topAnchor],
            [sky.heightAnchor constraintEqualToConstant:36]
        ]];

        UIView *ground = [UIView new];
        ground.backgroundColor = rgb(0xC28B4E);
        ground.translatesAutoresizingMaskIntoConstraints = NO;
        [self addSubview:ground];
        [NSLayoutConstraint activateConstraints:@[
            [ground.leadingAnchor constraintEqualToAnchor:self.leadingAnchor],
            [ground.trailingAnchor constraintEqualToAnchor:self.trailingAnchor],
            [ground.bottomAnchor constraintEqualToAnchor:self.bottomAnchor],
            [ground.heightAnchor constraintEqualToConstant:10]
        ]];

        _island = [UIView new];
        _island.backgroundColor = [UIColor colorWithWhite:0.08 alpha:0.92];
        _island.layer.cornerRadius = 3.0;
        [self addSubview:_island];

        _clockBox = [UIView new];
        _clockBox.backgroundColor = rgba(0xFFF6DE, 0.94);
        _clockBox.layer.cornerRadius = 5.0;
        _clockBox.layer.borderWidth = 0.5;
        _clockBox.layer.borderColor = rgba(0x6E4222, 0.45).CGColor;
        _clockLabel = mkLabel(@"9:40 AM", 9, UIFontWeightSemibold, rgb(0x4B2B14));
        _clockLabel.font = iosMonoDigits(9, UIFontWeightSemibold);
        _clockLabel.textAlignment = NSTextAlignmentCenter;
        [_clockBox addSubview:_clockLabel];
        pinAll(_clockLabel, _clockBox, 1);
        [self addSubview:_clockBox];

        _barContainer = [UIView new];
        [self addSubview:_barContainer];

        NSArray *titles = @[@"HIDE", @"SET", @"KEY", @"MENU", @"MODS"];
        NSArray *colors = @[rgba(0x1C2A32, 0.88), rgba(0x1C2A32, 0.88), rgba(0x224455, 0.88), rgba(0x664024, 0.88), rgba(0x483B66, 0.88)];
        NSMutableArray *ps = [NSMutableArray array];
        NSMutableArray *ls = [NSMutableArray array];
        for (NSUInteger i = 0; i < titles.count; i++) {
            UIView *pill = [UIView new];
            pill.backgroundColor = colors[i];
            pill.layer.cornerRadius = 4.0;
            pill.layer.cornerCurve = kCACornerCurveContinuous;
            UILabel *lbl = mkLabel(titles[i], 8.5, UIFontWeightSemibold, UIColor.whiteColor);
            lbl.textAlignment = NSTextAlignmentCenter;
            lbl.adjustsFontSizeToFitWidth = YES;
            lbl.minimumScaleFactor = 0.5;
            [pill addSubview:lbl];
            pinInsets(lbl, pill, UIEdgeInsetsMake(1, 2, 1, 2));
            [_barContainer addSubview:pill];
            [ps addObject:pill];
            [ls addObject:lbl];
        }
        _pills = ps;
        _pillLabels = ls;
    }
    return self;
}

-(void)updateWithConfig:(SDVUiConfig *)cfg {
    _config = cfg;
    [self setNeedsLayout];
    [self layoutIfNeeded];
}

-(void)layoutSubviews {
    [super layoutSubviews];
    CGFloat w = self.bounds.size.width;
    CGFloat h = self.bounds.size.height;
    if (w < 10 || h < 10) return;

    _island.frame = CGRectMake(4, (h - 24) * 0.5, 5, 24);
    _clockBox.frame = CGRectMake(w - 58, 6, 52, 20);
    _barContainer.frame = self.bounds;

    SDVUiConfig *c = _config ?: [SDVUiConfig new];
    CGFloat ratio = w / 1600.0;
    CGFloat mbScale = c.menuBarScale;
    CGFloat topY = MAX(4.0, c.menuBarTopY * ratio * 1.15);
    CGFloat curX = MAX(14.0, c.menuBarLeftX * ratio * 1.15);
    CGFloat btnH = MAX(12.0, MIN(h - topY - 4.0, 42.0 * mbScale * ratio * 1.35));
    CGFloat baseW = 64.0 * mbScale * ratio * 1.35;
    CGFloat gap = MAX(2.0, c.menuBarGap * ratio * 1.25);

    NSArray<NSNumber *> *widths = @[@(baseW), @(baseW), @(baseW), @(68.0 * mbScale * ratio * 1.35), @(72.0 * mbScale * ratio * 1.35)];
    NSArray<NSNumber *> *visible = @[@YES, @YES, @(c.showKeyboardBtn), @(c.showMenuBtn), @(c.showHotkeyDrawerBtn)];
    CGFloat alpha = sdvClampf(c.menuBarOpacity, 0.10f, 1.00f);

    for (NSUInteger i = 0; i < _pills.count; i++) {
        UIView *p = _pills[i];
        BOOL show = visible[i].boolValue;
        p.hidden = !show;
        if (!show) continue;
        CGFloat bw = MAX(18.0, widths[i].doubleValue);
        p.frame = CGRectMake(curX, topY, bw, btnH);
        p.alpha = alpha;
        _pillLabels[i].font = iosFont(MAX(7.0, MIN(12.0, btnH * 0.42)), UIFontWeightSemibold);
        curX += bw + gap;
    }
}
@end

// ---- v2.0.3 Live Custom Self-Made HUD & PC Key Preview Canvas ----
@interface SDVCustomHudPreviewView : UIView
@property(nonatomic, strong) SDVMobileCtrlConfig *config;
@property(nonatomic, assign) BOOL pcKeysFocusMode;
-(void)updateWithMobileConfig:(SDVMobileCtrlConfig *)cfg;
@end

@implementation SDVCustomHudPreviewView {
    UIView *_clockBox;
    NSArray<UIView *> *_hudPills;
    NSArray<UILabel *> *_hudLabels;
    NSArray<UIView *> *_pcPills;
    NSArray<UILabel *> *_pcLabels;
}

-(instancetype)initWithFrame:(CGRect)frame {
    self = [super initWithFrame:frame];
    if (self) {
        self.backgroundColor = rgb(0x52A858);
        self.layer.cornerRadius = 12.0;
        self.layer.cornerCurve = kCACornerCurveContinuous;
        self.layer.borderWidth = 0.7;
        self.layer.borderColor = sdvDynamicAuroraCardBorder().CGColor;
        self.clipsToBounds = YES;

        UIView *sky = [UIView new];
        sky.backgroundColor = rgb(0x5CBCE6);
        sky.translatesAutoresizingMaskIntoConstraints = NO;
        [self addSubview:sky];
        [NSLayoutConstraint activateConstraints:@[
            [sky.leadingAnchor constraintEqualToAnchor:self.leadingAnchor],
            [sky.trailingAnchor constraintEqualToAnchor:self.trailingAnchor],
            [sky.topAnchor constraintEqualToAnchor:self.topAnchor],
            [sky.heightAnchor constraintEqualToAnchor:self.heightAnchor multiplier:0.42]
        ]];

        UIView *pathStrip = [UIView new];
        pathStrip.backgroundColor = rgb(0xD4A263);
        pathStrip.translatesAutoresizingMaskIntoConstraints = NO;
        [self addSubview:pathStrip];
        [NSLayoutConstraint activateConstraints:@[
            [pathStrip.leadingAnchor constraintEqualToAnchor:self.leadingAnchor],
            [pathStrip.trailingAnchor constraintEqualToAnchor:self.trailingAnchor],
            [pathStrip.bottomAnchor constraintEqualToAnchor:self.bottomAnchor],
            [pathStrip.heightAnchor constraintEqualToConstant:11.0]
        ]];

        _clockBox = [UIView new];
        _clockBox.backgroundColor = rgba(0xFFF6DE, 0.94);
        _clockBox.layer.cornerRadius = 4.5;
        _clockBox.layer.borderWidth = 0.7;
        _clockBox.layer.borderColor = rgba(0x6E4222, 0.55).CGColor;
        UILabel *clk = mkLabel(@"9:40 AM", 8.5, UIFontWeightBold, rgb(0x4B2B14));
        clk.font = iosMonoDigits(8.5, UIFontWeightBold);
        clk.textAlignment = NSTextAlignmentCenter;
        [_clockBox addSubview:clk];
        pinAll(clk, _clockBox, 1);
        [self addSubview:_clockBox];

        NSArray<NSString *> *hudTitles = @[@"BAG", @"MAP", @"QST", @"SAVE", @"KEY", @"☺", @"HIDE", @"EDIT", @"<"];
        NSMutableArray *hp = [NSMutableArray array];
        NSMutableArray *hl = [NSMutableArray array];
        for (NSString *t in hudTitles) {
            UIView *v = [UIView new];
            UILabel *l = mkLabel(t, 8.5, UIFontWeightBold, UIColor.whiteColor);
            l.textAlignment = NSTextAlignmentCenter;
            l.adjustsFontSizeToFitWidth = YES;
            l.minimumScaleFactor = 0.55;
            [v addSubview:l];
            pinInsets(l, v, UIEdgeInsetsMake(1, 2, 1, 2));
            [self addSubview:v];
            [hp addObject:v];
            [hl addObject:l];
        }
        _hudPills = hp;
        _hudLabels = hl;

        NSArray<NSString *> *pcTitles = @[@"P", @"I", @"F1", @"ESC"];
        NSMutableArray *pp = [NSMutableArray array];
        NSMutableArray *pl = [NSMutableArray array];
        for (NSString *t in pcTitles) {
            UIView *v = [UIView new];
            UILabel *l = mkLabel(t, 9.5, UIFontWeightBold, UIColor.whiteColor);
            l.textAlignment = NSTextAlignmentCenter;
            l.adjustsFontSizeToFitWidth = YES;
            l.minimumScaleFactor = 0.6;
            [v addSubview:l];
            pinInsets(l, v, UIEdgeInsetsMake(1, 2, 1, 2));
            [self addSubview:v];
            [pp addObject:v];
            [pl addObject:l];
        }
        _pcPills = pp;
        _pcLabels = pl;
    }
    return self;
}

-(void)updateWithMobileConfig:(SDVMobileCtrlConfig *)cfg {
    _config = cfg;
    [self setNeedsLayout];
    [self layoutIfNeeded];
}

-(void)stylePreviewPill:(UIView *)pill label:(UILabel *)lbl style:(NSInteger)style hex:(NSString *)hex opacity:(float)opacity {
    UIColor *base = sdvHexToUIColor(hex, rgb(0x6B4423));
    BOOL light = sdvColorIsLight(base);
    pill.backgroundColor = [base colorWithAlphaComponent:(style == 1 ? 0.88 : 0.94)];
    pill.alpha = sdvClampf(opacity, 0.15f, 1.00f);
    if (style == 1) {
        pill.layer.cornerRadius = MAX(5.0, pill.bounds.size.height * 0.36);
        pill.layer.cornerCurve = kCACornerCurveContinuous;
        pill.layer.borderWidth = 1.0;
        pill.layer.borderColor = (light ? rgba(0x242E40, 0.32) : [UIColor colorWithWhite:1.0 alpha:0.46]).CGColor;
        lbl.font = iosFont(MAX(7.5, MIN(12.0, pill.bounds.size.height * 0.45)), UIFontWeightSemibold);
    } else {
        pill.layer.cornerRadius = 1.5;
        pill.layer.borderWidth = 1.6;
        pill.layer.borderColor = (light ? rgba(0x222630, 0.72) : rgba(0x18100A, 0.85)).CGColor;
        lbl.font = [UIFont monospacedSystemFontOfSize:MAX(7.0, MIN(11.5, pill.bounds.size.height * 0.44)) weight:UIFontWeightBold];
    }
    lbl.textColor = light ? rgb(0x1A1C24) : rgb(0xFCF6E8);
}

-(void)layoutSubviews {
    [super layoutSubviews];
    CGFloat w = self.bounds.size.width;
    CGFloat h = self.bounds.size.height;
    if (w < 40.0 || h < 30.0) return;

    _clockBox.frame = CGRectMake(w - 56.0, 6.0, 50.0, 18.0);
    SDVMobileCtrlConfig *c = _config ?: [SDVMobileCtrlConfig defaults];

    // 1. Top Utility Bar live preview
    NSInteger mask = c.hudMask;
    BOOL vis[9] = {
        ((mask >> 0) & 1) != 0,
        ((mask >> 1) & 1) != 0,
        ((mask >> 2) & 1) != 0,
        ((mask >> 3) & 1) != 0,
        ((mask >> 4) & 1) != 0,
        c.showEmoteButton,
        ((mask >> 5) & 1) != 0,
        ((mask >> 6) & 1) != 0,
        YES
    };
    CGFloat unitMult[9] = {1.85, 1.85, 1.85, 2.15, 1.85, 1.25, 2.15, 2.15, 1.10};
    CGFloat pillH = MAX(12.0, MIN(28.0, 17.5 * sdvClampf(c.hudScale, 0.65f, 1.50f)));
    CGFloat gap = MAX(2.0, pillH * 0.16);
    CGFloat startX = MAX(6.0, MIN(w - 72.0, c.topBarX * w));
    CGFloat maxRight = w - 62.0;

    CGFloat totalUnits = 0.0;
    NSInteger visCount = 0;
    for (int i = 0; i < 9; i++) {
        if (vis[i]) { totalUnits += unitMult[i]; visCount++; }
    }
    CGFloat estW = totalUnits * pillH + MAX(0, visCount - 1) * gap;
    CGFloat availW = MAX(48.0, maxRight - startX);
    if (estW > availW) {
        pillH = MAX(11.0, pillH * (availW / MAX(1.0, estW)));
        gap = MAX(1.5, pillH * 0.15);
    }
    CGFloat startY = MAX(4.0, MIN(h - pillH - 4.0, c.topBarY * h));

    CGFloat cx = startX;
    for (int i = 0; i < 9; i++) {
        UIView *p = _hudPills[i];
        BOOL show = c.showTopUtility && vis[i];
        p.hidden = !show;
        if (!show) continue;
        CGFloat bw = MAX(13.0, pillH * unitMult[i]);
        p.frame = CGRectMake(cx, startY, bw, pillH);
        [self stylePreviewPill:p label:_hudLabels[i] style:c.hudStyle hex:c.hudColorHex opacity:c.hudOpacity];
        cx += bw + gap;
    }

    // 2. Custom PC Keys live preview (bottom-right cluster)
    NSInteger pcSt = c.pcKeySyncHud ? c.hudStyle : c.pcKeyStyle;
    NSString *pcHex = c.pcKeySyncHud ? c.hudColorHex : c.pcKeyColorHex;
    float pcOp = c.pcKeySyncHud ? c.hudOpacity : c.pcKeyOpacity;
    float pcSc = sdvClampf(c.pcKeyScale, 0.65f, 1.50f);

    CGFloat kw = MAX(20.0, MIN(48.0, 29.0 * pcSc));
    CGFloat kh = MAX(16.0, MIN(34.0, 22.0 * pcSc));
    CGFloat kgap = 5.0;
    NSUInteger showCount = _pcKeysFocusMode ? 4 : 2;
    CGFloat rowW = showCount * kw + (showCount - 1) * kgap;
    CGFloat px0 = _pcKeysFocusMode ? ((w - rowW) * 0.5) : (w - rowW - 10.0);
    CGFloat py0 = _pcKeysFocusMode ? ((h - kh) * 0.62) : (h - kh - 10.0);
    for (NSUInteger i = 0; i < _pcPills.count; i++) {
        UIView *p = _pcPills[i];
        BOOL show = (i < showCount);
        p.hidden = !show;
        if (!show) continue;
        p.frame = CGRectMake(px0 + i * (kw + kgap), py0, kw, kh);
        [self stylePreviewPill:p label:_pcLabels[i] style:pcSt hex:pcHex opacity:pcOp];
    }
}
@end

// ============================================================================
// ANIMATED DISCORD COMMUNITY COMPONENTS (Aurora Mesh · Vector Clyde · Sparkles)
// ============================================================================
static UIBezierPath *sdvDiscordClydePath(CGRect box) {
    CGFloat ox = box.origin.x;
    CGFloat oy = box.origin.y;
    CGFloat sx = box.size.width / 24.0;
    CGFloat sy = box.size.height / 24.0;
    UIBezierPath *p = [UIBezierPath bezierPath];
    p.usesEvenOddFillRule = YES;
    #define DCP(px, py) CGPointMake(ox + (px) * sx, oy + (py) * sy)
    [p moveToPoint:DCP(20.3170, 4.3698)];
    [p addCurveToPoint:DCP(15.4319, 2.8546) controlPoint1:DCP(18.7610, 3.6556) controlPoint2:DCP(17.1189, 3.1462)];
    [p addCurveToPoint:DCP(15.3534, 2.8917) controlPoint1:DCP(15.4006, 2.8488) controlPoint2:DCP(15.3688, 2.8638)];
    [p addCurveToPoint:DCP(14.7451, 4.1412) controlPoint1:DCP(15.1424, 3.2670) controlPoint2:DCP(14.9087, 3.7565)];
    [p addCurveToPoint:DCP(9.2583, 4.1412) controlPoint1:DCP(12.9004, 3.8650) controlPoint2:DCP(11.0651, 3.8650)];
    [p addCurveToPoint:DCP(8.6406, 2.8917) controlPoint1:DCP(9.0947, 3.7479) controlPoint2:DCP(8.8525, 3.2670)];
    [p addCurveToPoint:DCP(8.5621, 2.8547) controlPoint1:DCP(8.6246, 2.8645) controlPoint2:DCP(8.5933, 2.8497)];
    [p addCurveToPoint:DCP(3.6769, 4.3697) controlPoint1:DCP(6.8749, 3.1457) controlPoint2:DCP(5.2327, 3.6549)];
    [p addCurveToPoint:DCP(3.6448, 4.3974) controlPoint1:DCP(3.6636, 4.3754) controlPoint2:DCP(3.6524, 4.3851)];
    [p addCurveToPoint:DCP(0.0992, 18.0578) controlPoint1:DCP(0.5334, 9.0458) controlPoint2:DCP(-0.3190, 13.5799)];
    [p addCurveToPoint:DCP(0.1304, 18.1139) controlPoint1:DCP(0.1016, 18.0799) controlPoint2:DCP(0.1129, 18.1002)];
    [p addCurveToPoint:DCP(6.1233, 21.1433) controlPoint1:DCP(2.1832, 19.6215) controlPoint2:DCP(4.1717, 20.5367)];
    [p addCurveToPoint:DCP(6.2075, 21.1157) controlPoint1:DCP(6.1543, 21.1526) controlPoint2:DCP(6.1880, 21.1415)];
    [p addCurveToPoint:DCP(7.4335, 19.1215) controlPoint1:DCP(6.6691, 20.4853) controlPoint2:DCP(7.0806, 19.8205)];
    [p addCurveToPoint:DCP(7.4364, 19.0593) controlPoint1:DCP(7.4433, 19.1021) controlPoint2:DCP(7.4444, 19.0795)];
    [p addCurveToPoint:DCP(7.3919, 19.0158) controlPoint1:DCP(7.4285, 19.0391) controlPoint2:DCP(7.4123, 19.0233)];
    [p addCurveToPoint:DCP(5.5197, 18.1235) controlPoint1:DCP(6.7391, 18.7682) controlPoint2:DCP(6.1176, 18.4663)];
    [p addCurveToPoint:DCP(5.4818, 18.0617) controlPoint1:DCP(5.4976, 18.1105) controlPoint2:DCP(5.4834, 18.0873)];
    [p addCurveToPoint:DCP(5.5121, 17.9958) controlPoint1:DCP(5.4803, 18.0361) controlPoint2:DCP(5.4917, 18.0113)];
    [p addCurveToPoint:DCP(5.8839, 17.7044) controlPoint1:DCP(5.6379, 17.9015) controlPoint2:DCP(5.7638, 17.8035)];
    [p addCurveToPoint:DCP(5.9615, 17.6939) controlPoint1:DCP(5.9056, 17.6865) controlPoint2:DCP(5.9358, 17.6824)];
    [p addCurveToPoint:DCP(18.0229, 17.6939) controlPoint1:DCP(9.8893, 19.4872) controlPoint2:DCP(14.1415, 19.4872)];
    [p addCurveToPoint:DCP(18.1014, 17.7034) controlPoint1:DCP(18.0487, 17.6816) controlPoint2:DCP(18.0793, 17.6854)];
    [p addCurveToPoint:DCP(18.4742, 17.9958) controlPoint1:DCP(18.2216, 17.8024) controlPoint2:DCP(18.3474, 17.9015)];
    [p addCurveToPoint:DCP(18.5049, 18.0614) controlPoint1:DCP(18.4947, 18.0112) controlPoint2:DCP(18.5062, 18.0358)];
    [p addCurveToPoint:DCP(18.4676, 18.1234) controlPoint1:DCP(18.5035, 18.0869) controlPoint2:DCP(18.4896, 18.1102)];
    [p addCurveToPoint:DCP(16.5946, 19.0148) controlPoint1:DCP(17.8695, 18.4727) controlPoint2:DCP(17.2429, 18.7709)];
    [p addCurveToPoint:DCP(16.5504, 19.0590) controlPoint1:DCP(16.5742, 19.0226) controlPoint2:DCP(16.5582, 19.0387)];
    [p addCurveToPoint:DCP(16.5539, 19.1215) controlPoint1:DCP(16.5426, 19.0794) controlPoint2:DCP(16.5439, 19.1021)];
    [p addCurveToPoint:DCP(17.7789, 21.1147) controlPoint1:DCP(16.9143, 19.8195) controlPoint2:DCP(17.3258, 20.4843)];
    [p addCurveToPoint:DCP(17.8631, 21.1433) controlPoint1:DCP(17.7978, 21.1413) controlPoint2:DCP(17.8319, 21.1529)];
    [p addCurveToPoint:DCP(23.8654, 18.1139) controlPoint1:DCP(19.8241, 20.5366) controlPoint2:DCP(21.8126, 19.6214)];
    [p addCurveToPoint:DCP(23.8967, 18.0587) controlPoint1:DCP(23.8833, 18.1009) controlPoint2:DCP(23.8947, 18.0807)];
    [p addCurveToPoint:DCP(20.3482, 4.3983) controlPoint1:DCP(24.3971, 12.8817) controlPoint2:DCP(23.0585, 8.3848)];
    [p addCurveToPoint:DCP(20.3170, 4.3697) controlPoint1:DCP(20.3415, 4.3854) controlPoint2:DCP(20.3305, 4.3752)];
    [p closePath];
    // Left eye cutout
    [p moveToPoint:DCP(8.0200, 15.3312)];
    [p addCurveToPoint:DCP(5.8631, 12.9122) controlPoint1:DCP(6.8375, 15.3312) controlPoint2:DCP(5.8631, 14.2455)];
    [p addCurveToPoint:DCP(8.0201, 10.4933) controlPoint1:DCP(5.8631, 11.5790) controlPoint2:DCP(6.8186, 10.4933)];
    [p addCurveToPoint:DCP(10.1769, 12.9123) controlPoint1:DCP(9.2309, 10.4933) controlPoint2:DCP(10.1958, 11.5885)];
    [p addCurveToPoint:DCP(8.0200, 15.3312) controlPoint1:DCP(10.1769, 14.2455) controlPoint2:DCP(9.2214, 15.3312)];
    [p closePath];
    // Right eye cutout
    [p moveToPoint:DCP(15.9948, 15.3312)];
    [p addCurveToPoint:DCP(13.8379, 12.9122) controlPoint1:DCP(14.8123, 15.3312) controlPoint2:DCP(13.8379, 14.2455)];
    [p addCurveToPoint:DCP(15.9948, 10.4933) controlPoint1:DCP(13.8379, 11.5790) controlPoint2:DCP(14.7933, 10.4933)];
    [p addCurveToPoint:DCP(18.1516, 12.9123) controlPoint1:DCP(17.2056, 10.4933) controlPoint2:DCP(18.1705, 11.5885)];
    [p addCurveToPoint:DCP(15.9948, 15.3312) controlPoint1:DCP(18.1516, 14.2455) controlPoint2:DCP(17.2056, 15.3312)];
    [p closePath];
    #undef DCP
    return p;
}

static UIImage *sdvDiscordClydeImage(CGFloat ptSize, UIColor *fillColor) {
    UIGraphicsImageRendererFormat *fmt = [UIGraphicsImageRendererFormat defaultFormat];
    fmt.opaque = NO;
    UIGraphicsImageRenderer *ren = [[UIGraphicsImageRenderer alloc] initWithSize:CGSizeMake(ptSize, ptSize) format:fmt];
    return [ren imageWithActions:^(UIGraphicsImageRendererContext *ctx) {
        (void)ctx;
        [(fillColor ?: UIColor.whiteColor) setFill];
        [sdvDiscordClydePath(CGRectMake(0, 0, ptSize, ptSize)) fill];
    }];
}

static UIBezierPath *sdvFourPointStarPath(CGFloat r) {
    UIBezierPath *p = [UIBezierPath bezierPath];
    CGFloat c = r * 0.22;
    [p moveToPoint:CGPointMake(0, -r)];
    [p addQuadCurveToPoint:CGPointMake(r, 0) controlPoint:CGPointMake(c, -c)];
    [p addQuadCurveToPoint:CGPointMake(0, r) controlPoint:CGPointMake(c, c)];
    [p addQuadCurveToPoint:CGPointMake(-r, 0) controlPoint:CGPointMake(-c, c)];
    [p addQuadCurveToPoint:CGPointMake(0, -r) controlPoint:CGPointMake(-c, -c)];
    [p closePath];
    return p;
}

static void sdvSpawnDiscordSparkleBurst(UIView *hostView, CGPoint origin, CGFloat maxDist) {
    if (!hostView || UIAccessibilityIsReduceMotionEnabled()) return;
    NSArray<UIColor *> *palette = @[
        UIColor.whiteColor,
        rgb(0xFDE047), // Stardew Gold
        rgb(0x34D399), // Live Emerald
        rgb(0x67E8F9), // Crystal Cyan
        rgb(0xC084FC)  // Amethyst Violet
    ];
    NSInteger count = 14;
    for (NSInteger i = 0; i < count; i++) {
        CAShapeLayer *sp = [CAShapeLayer layer];
        BOOL isStar = (i % 2 == 0);
        CGFloat sz = isStar ? (5.2 + (i % 3) * 1.4) : (2.6 + (i % 2) * 1.0);
        sp.path = isStar ? sdvFourPointStarPath(sz).CGPath : [UIBezierPath bezierPathWithOvalInRect:CGRectMake(-sz, -sz, sz * 2.0, sz * 2.0)].CGPath;
        sp.fillColor = palette[(NSUInteger)i % palette.count].CGColor;
        sp.position = origin;
        [hostView.layer addSublayer:sp];

        CGFloat baseAng = ((CGFloat)i / (CGFloat)count) * (CGFloat)(M_PI * 2.0) + ((i % 3) - 1) * 0.11;
        CGFloat dist = maxDist * (0.58 + (CGFloat)((i * 37) % 45) / 100.0);
        CGPoint dst = CGPointMake(origin.x + cos(baseAng) * dist, origin.y + sin(baseAng) * dist);

        CABasicAnimation *posAnim = [CABasicAnimation animationWithKeyPath:@"position"];
        posAnim.fromValue = [NSValue valueWithCGPoint:origin];
        posAnim.toValue = [NSValue valueWithCGPoint:dst];
        posAnim.timingFunction = [CAMediaTimingFunction functionWithName:kCAMediaTimingFunctionEaseOut];

        CAKeyframeAnimation *scAnim = [CAKeyframeAnimation animationWithKeyPath:@"transform.scale"];
        scAnim.values = @[@(0.25), @(1.25), @(0.85), @(0.05)];
        scAnim.keyTimes = @[@(0.0), @(0.28), @(0.72), @(1.0)];

        CABasicAnimation *rotAnim = [CABasicAnimation animationWithKeyPath:@"transform.rotation.z"];
        rotAnim.fromValue = @(0.0);
        rotAnim.toValue = @((i % 2 == 0 ? 1.0 : -1.0) * M_PI * 0.85);

        CAKeyframeAnimation *opAnim = [CAKeyframeAnimation animationWithKeyPath:@"opacity"];
        opAnim.values = @[@(1.0), @(1.0), @(0.0)];
        opAnim.keyTimes = @[@(0.0), @(0.55), @(1.0)];

        CAAnimationGroup *grp = [CAAnimationGroup animation];
        grp.animations = @[posAnim, scAnim, rotAnim, opAnim];
        grp.duration = 0.56;
        grp.fillMode = kCAFillModeForwards;
        grp.removedOnCompletion = NO;
        [sp addAnimation:grp forKey:@"sdvSparkleBurst"];

        dispatch_after(dispatch_time(DISPATCH_TIME_NOW, (int64_t)(0.60 * NSEC_PER_SEC)), dispatch_get_main_queue(), ^{
            [sp removeFromSuperlayer];
        });
    }
}

// Compact Animated Top-Bar Pill (visible across all 9 tabs!)
@interface SDVDiscordPillControl : UIControl
-(void)playTapCelebration;
@end

@implementation SDVDiscordPillControl {
    CAGradientLayer *_bgGrad;
    CAGradientLayer *_sheenGrad;
    UIImageView *_clydeView;
    UILabel *_titleLbl;
    UIView *_dotWrap;
    CAShapeLayer *_radarRing;
}

-(instancetype)initWithFrame:(CGRect)frame {
    self = [super initWithFrame:frame];
    if (self) {
        self.layer.cornerRadius = 13.5;
        self.layer.cornerCurve = kCACornerCurveContinuous;
        self.layer.borderWidth = 0.75;
        self.layer.borderColor = [UIColor colorWithWhite:1.0 alpha:0.30].CGColor;
        self.clipsToBounds = YES;
        self.translatesAutoresizingMaskIntoConstraints = NO;
        [self.heightAnchor constraintEqualToConstant:27.0].active = YES;
        [self setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
        [self setContentCompressionResistancePriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];

        _bgGrad = [CAGradientLayer layer];
        _bgGrad.colors = @[
            (id)rgb(0x4F46E5).CGColor,
            (id)rgb(0x5865F2).CGColor,
            (id)rgb(0x7C3AED).CGColor
        ];
        _bgGrad.startPoint = CGPointMake(0.0, 0.15);
        _bgGrad.endPoint = CGPointMake(1.0, 0.85);
        [self.layer addSublayer:_bgGrad];

        _sheenGrad = [CAGradientLayer layer];
        _sheenGrad.colors = @[
            (id)[UIColor colorWithWhite:1.0 alpha:0.0].CGColor,
            (id)[UIColor colorWithWhite:1.0 alpha:0.28].CGColor,
            (id)[UIColor colorWithWhite:1.0 alpha:0.0].CGColor
        ];
        _sheenGrad.startPoint = CGPointMake(0.0, 0.0);
        _sheenGrad.endPoint = CGPointMake(1.0, 0.35);
        _sheenGrad.locations = @[@(-0.8), @(-0.4), @(0.0)];
        [self.layer addSublayer:_sheenGrad];

        UIStackView *row = mkHStack(5.5);
        row.userInteractionEnabled = NO;

        _clydeView = [[UIImageView alloc] initWithImage:sdvDiscordClydeImage(14.5, UIColor.whiteColor)];
        _clydeView.contentMode = UIViewContentModeScaleAspectFit;
        _clydeView.translatesAutoresizingMaskIntoConstraints = NO;
        [_clydeView.widthAnchor constraintEqualToConstant:14.5].active = YES;
        [_clydeView.heightAnchor constraintEqualToConstant:14.5].active = YES;

        _titleLbl = mkLabel(@"Discord", 11.5, UIFontWeightBold, UIColor.whiteColor);
        _titleLbl.numberOfLines = 1;

        _dotWrap = [UIView new];
        _dotWrap.translatesAutoresizingMaskIntoConstraints = NO;
        [_dotWrap.widthAnchor constraintEqualToConstant:8.0].active = YES;
        [_dotWrap.heightAnchor constraintEqualToConstant:8.0].active = YES;

        _radarRing = [CAShapeLayer layer];
        _radarRing.path = [UIBezierPath bezierPathWithOvalInRect:CGRectMake(1.0, 1.0, 6.0, 6.0)].CGPath;
        _radarRing.fillColor = rgb(0x4ADE80).CGColor;
        _radarRing.frame = CGRectMake(0, 0, 8.0, 8.0);
        [_dotWrap.layer addSublayer:_radarRing];

        UIView *coreDot = [[UIView alloc] initWithFrame:CGRectMake(1.0, 1.0, 6.0, 6.0)];
        coreDot.backgroundColor = rgb(0x22C55E);
        coreDot.layer.cornerRadius = 3.0;
        coreDot.layer.borderWidth = 0.75;
        coreDot.layer.borderColor = [UIColor colorWithWhite:1.0 alpha:0.85].CGColor;
        [_dotWrap addSubview:coreDot];

        [row addArrangedSubview:_clydeView];
        [row addArrangedSubview:_titleLbl];
        [row addArrangedSubview:_dotWrap];
        [self addSubview:row];
        pinInsets(row, self, UIEdgeInsetsMake(4, 10, 4, 9));

        [self updateStatsLabelAnimated:NO];
        [NSNotificationCenter.defaultCenter addObserver:self selector:@selector(onStatsUpdated:) name:kSDVDiscordStatsNotification object:nil];
        [NSNotificationCenter.defaultCenter addObserver:self selector:@selector(onAmbientPrefChanged:) name:kSDVAuroraPrefChangedNotification object:nil];
        [NSNotificationCenter.defaultCenter addObserver:self selector:@selector(onAmbientPrefChanged:) name:NSProcessInfoPowerStateDidChangeNotification object:nil];
        [NSNotificationCenter.defaultCenter addObserver:self selector:@selector(onAmbientPrefChanged:) name:UIAccessibilityReduceMotionStatusDidChangeNotification object:nil];
    }
    return self;
}

-(void)dealloc {
    [NSNotificationCenter.defaultCenter removeObserver:self];
}

-(void)stopAmbientAnimations {
    [_sheenGrad removeAnimationForKey:@"sdvPillSheen"];
    [_radarRing removeAnimationForKey:@"sdvPillRadar"];
    [_clydeView.layer removeAnimationForKey:@"sdvPillBob"];
}

-(void)onAmbientPrefChanged:(NSNotification *)n {
    (void)n;
    dispatch_async(dispatch_get_main_queue(), ^{
        if (self.window && !sdvShouldPauseAmbientEffects()) [self startAmbientAnimations];
        else [self stopAmbientAnimations];
    });
}

-(void)didMoveToWindow {
    [super didMoveToWindow];
    if (self.window) [self startAmbientAnimations];
    else [self stopAmbientAnimations];
}

-(void)layoutSubviews {
    [super layoutSubviews];
    [CATransaction begin];
    [CATransaction setDisableActions:YES];
    _bgGrad.frame = self.bounds;
    _sheenGrad.frame = CGRectInset(self.bounds, -16.0, 0);
    [CATransaction commit];
}

-(void)onStatsUpdated:(NSNotification *)n {
    (void)n;
    [self updateStatsLabelAnimated:YES];
}

-(void)updateStatsLabelAnimated:(BOOL)animated {
    NSInteger on = sdvDiscordOnlineCount();
    NSString *txt = (on > 0) ? [NSString stringWithFormat:@"Discord · %ld", (long)on] : @"Discord";
    if ([_titleLbl.text isEqualToString:txt]) return;
    if (animated && !UIAccessibilityIsReduceMotionEnabled()) {
        [UIView transitionWithView:_titleLbl duration:0.22 options:UIViewAnimationOptionTransitionCrossDissolve animations:^{
            self->_titleLbl.text = txt;
        } completion:nil];
    } else {
        _titleLbl.text = txt;
    }
}

-(void)startAmbientAnimations {
    if (sdvShouldPauseAmbientEffects()) return;
    if (![_sheenGrad animationForKey:@"sdvPillSheen"]) {
        CABasicAnimation *sh = [CABasicAnimation animationWithKeyPath:@"locations"];
        sh.fromValue = @[@(-0.85), @(-0.42), @(0.0)];
        sh.toValue = @[@(1.0), @(1.42), @(1.85)];
        sh.duration = 3.6;
        sh.repeatCount = HUGE_VALF;
        sh.removedOnCompletion = NO;
        [_sheenGrad addAnimation:sh forKey:@"sdvPillSheen"];
    }
    if (![_radarRing animationForKey:@"sdvPillRadar"]) {
        CABasicAnimation *sc = [CABasicAnimation animationWithKeyPath:@"transform.scale"];
        sc.fromValue = @(1.0);
        sc.toValue = @(2.35);
        CABasicAnimation *op = [CABasicAnimation animationWithKeyPath:@"opacity"];
        op.fromValue = @(0.85);
        op.toValue = @(0.0);
        CAAnimationGroup *g = [CAAnimationGroup animation];
        g.animations = @[sc, op];
        g.duration = 1.85;
        g.repeatCount = HUGE_VALF;
        g.timingFunction = [CAMediaTimingFunction functionWithName:kCAMediaTimingFunctionEaseOut];
        g.removedOnCompletion = NO;
        [_radarRing addAnimation:g forKey:@"sdvPillRadar"];
    }
    if (![_clydeView.layer animationForKey:@"sdvPillBob"]) {
        CABasicAnimation *bob = [CABasicAnimation animationWithKeyPath:@"transform.translation.y"];
        bob.fromValue = @(-0.9);
        bob.toValue = @(0.9);
        bob.duration = 1.6;
        bob.autoreverses = YES;
        bob.repeatCount = HUGE_VALF;
        bob.timingFunction = [CAMediaTimingFunction functionWithName:kCAMediaTimingFunctionEaseInEaseOut];
        bob.removedOnCompletion = NO;
        [_clydeView.layer addAnimation:bob forKey:@"sdvPillBob"];
    }
}

-(void)setHighlighted:(BOOL)highlighted {
    [super setHighlighted:highlighted];
    if (highlighted) {
        [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    }
    [UIView animateWithDuration:(highlighted ? 0.11 : 0.36)
                          delay:0
         usingSpringWithDamping:(highlighted ? 1.0 : 0.52)
          initialSpringVelocity:(highlighted ? 0.0 : 0.85)
                        options:UIViewAnimationOptionAllowUserInteraction | UIViewAnimationOptionBeginFromCurrentState
                     animations:^{
        self.transform = highlighted ? CGAffineTransformMakeScale(0.92, 0.92) : CGAffineTransformIdentity;
        self.alpha = highlighted ? 0.88 : 1.0;
    } completion:nil];
}

-(void)playTapCelebration {
    if (!UIAccessibilityIsReduceMotionEnabled()) {
        CAKeyframeAnimation *spin = [CAKeyframeAnimation animationWithKeyPath:@"transform.rotation.z"];
        spin.values = @[@(0.0), @(-0.22), @(M_PI * 2.0)];
        spin.keyTimes = @[@(0.0), @(0.18), @(1.0)];
        spin.duration = 0.45;
        spin.timingFunction = [CAMediaTimingFunction functionWithName:kCAMediaTimingFunctionEaseInEaseOut];
        [_clydeView.layer addAnimation:spin forKey:@"sdvTapSpin"];

        if (self.superview) {
            CGPoint pt = [self.superview convertPoint:CGPointMake(CGRectGetMidX(self.bounds), CGRectGetMidY(self.bounds)) fromView:self];
            sdvSpawnDiscordSparkleBurst(self.superview, pt, 34.0);
        }
    }
}
@end

// Full Interactive Hero Discord Community Card (Tab 0 Setup/Install, Tab 4 Co-op, Tab 7 Credit)
@interface SDVDiscordHeroCard : UIControl
-(instancetype)initWithCustomSubtitle:(NSString *)customSubtitle;
-(void)playTapCelebration;
@end

@implementation SDVDiscordHeroCard {
    CAGradientLayer *_auroraGrad;
    CAGradientLayer *_orbCyan;
    CAGradientLayer *_orbViolet;
    CAGradientLayer *_sheenGrad;
    UIView *_mascotBox;
    UIImageView *_clydeView;
    NSArray<CAShapeLayer *> *_starLayers;
    CAShapeLayer *_liveRadarRing;
    UILabel *_liveStatsLbl;
    UIView *_ctaPill;
    UIImageView *_ctaArrow;
}

-(instancetype)initWithCustomSubtitle:(NSString *)customSubtitle {
    self = [super initWithFrame:CGRectZero];
    if (self) {
        self.layer.cornerRadius = 16.0;
        self.layer.cornerCurve = kCACornerCurveContinuous;
        self.layer.borderWidth = 1.0;
        self.layer.borderColor = [UIColor colorWithWhite:1.0 alpha:0.26].CGColor;
        self.clipsToBounds = YES;

        // 1. Deep Cosmic Blurple -> Indigo -> Amethyst Aurora Gradient
        _auroraGrad = [CAGradientLayer layer];
        _auroraGrad.colors = @[
            (id)rgb(0x312E81).CGColor,
            (id)rgb(0x4F46E5).CGColor,
            (id)rgb(0x5865F2).CGColor,
            (id)rgb(0x7C3AED).CGColor
        ];
        _auroraGrad.locations = @[@(0.0), @(0.35), @(0.70), @(1.0)];
        _auroraGrad.startPoint = CGPointMake(0.0, 0.0);
        _auroraGrad.endPoint = CGPointMake(1.0, 1.0);
        [self.layer addSublayer:_auroraGrad];

        // 2. Soft Drifting Radial Glow Orbs
        _orbCyan = [CAGradientLayer layer];
        _orbCyan.type = kCAGradientLayerRadial;
        _orbCyan.colors = @[
            (id)[rgb(0x38BDF8) colorWithAlphaComponent:0.32].CGColor,
            (id)[rgb(0x38BDF8) colorWithAlphaComponent:0.0].CGColor
        ];
        _orbCyan.startPoint = CGPointMake(0.5, 0.5);
        _orbCyan.endPoint = CGPointMake(1.0, 1.0);
        [self.layer addSublayer:_orbCyan];

        _orbViolet = [CAGradientLayer layer];
        _orbViolet.type = kCAGradientLayerRadial;
        _orbViolet.colors = @[
            (id)[rgb(0xE879F9) colorWithAlphaComponent:0.28].CGColor,
            (id)[rgb(0xE879F9) colorWithAlphaComponent:0.0].CGColor
        ];
        _orbViolet.startPoint = CGPointMake(0.5, 0.5);
        _orbViolet.endPoint = CGPointMake(1.0, 1.0);
        [self.layer addSublayer:_orbViolet];

        // 3. Holographic Diagonal Shimmer Sweep
        _sheenGrad = [CAGradientLayer layer];
        _sheenGrad.colors = @[
            (id)[UIColor colorWithWhite:1.0 alpha:0.0].CGColor,
            (id)[UIColor colorWithWhite:1.0 alpha:0.18].CGColor,
            (id)[UIColor colorWithWhite:1.0 alpha:0.0].CGColor
        ];
        _sheenGrad.startPoint = CGPointMake(0.0, 0.0);
        _sheenGrad.endPoint = CGPointMake(1.0, 0.42);
        _sheenGrad.locations = @[@(-0.7), @(-0.35), @(0.0)];
        [self.layer addSublayer:_sheenGrad];

        // 4. Content Row (non-interactive subviews so whole card acts as responsive UIControl)
        UIStackView *mainRow = mkHStack(13.0);
        mainRow.userInteractionEnabled = NO;

        // Left Mascot Stage (54x54) with Frosted Squircle + Levitating Clyde + 4 Twinkling Stars
        UIView *stage = [UIView new];
        stage.translatesAutoresizingMaskIntoConstraints = NO;
        [stage.widthAnchor constraintEqualToConstant:54.0].active = YES;
        [stage.heightAnchor constraintEqualToConstant:54.0].active = YES;
        [stage setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
        [stage setContentCompressionResistancePriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];

        _mascotBox = [UIView new];
        _mascotBox.backgroundColor = [UIColor colorWithWhite:1.0 alpha:0.17];
        _mascotBox.layer.cornerRadius = 14.5;
        _mascotBox.layer.cornerCurve = kCACornerCurveContinuous;
        _mascotBox.layer.borderWidth = 1.0;
        _mascotBox.layer.borderColor = [UIColor colorWithWhite:1.0 alpha:0.36].CGColor;
        _mascotBox.translatesAutoresizingMaskIntoConstraints = NO;
        [stage addSubview:_mascotBox];
        [NSLayoutConstraint activateConstraints:@[
            [_mascotBox.centerXAnchor constraintEqualToAnchor:stage.centerXAnchor],
            [_mascotBox.centerYAnchor constraintEqualToAnchor:stage.centerYAnchor],
            [_mascotBox.widthAnchor constraintEqualToConstant:48.0],
            [_mascotBox.heightAnchor constraintEqualToConstant:48.0]
        ]];

        _clydeView = [[UIImageView alloc] initWithImage:sdvDiscordClydeImage(27.0, UIColor.whiteColor)];
        _clydeView.contentMode = UIViewContentModeScaleAspectFit;
        _clydeView.translatesAutoresizingMaskIntoConstraints = NO;
        [_mascotBox addSubview:_clydeView];
        [NSLayoutConstraint activateConstraints:@[
            [_clydeView.centerXAnchor constraintEqualToAnchor:_mascotBox.centerXAnchor],
            [_clydeView.centerYAnchor constraintEqualToAnchor:_mascotBox.centerYAnchor],
            [_clydeView.widthAnchor constraintEqualToConstant:27.0],
            [_clydeView.heightAnchor constraintEqualToConstant:27.0]
        ]];

        NSArray<NSValue *> *starPts = @[
            [NSValue valueWithCGPoint:CGPointMake(5.0, 6.0)],
            [NSValue valueWithCGPoint:CGPointMake(49.5, 8.0)],
            [NSValue valueWithCGPoint:CGPointMake(48.0, 47.5)],
            [NSValue valueWithCGPoint:CGPointMake(6.5, 46.5)]
        ];
        NSArray<UIColor *> *starCols = @[rgb(0xFDE047), rgb(0x67E8F9), rgb(0x6EE7B7), UIColor.whiteColor];
        NSArray<NSNumber *> *starRadii = @[@(4.8), @(3.8), @(4.2), @(3.4)];
        NSMutableArray<CAShapeLayer *> *sLayers = [NSMutableArray array];
        for (NSUInteger i = 0; i < starPts.count; i++) {
            CAShapeLayer *st = [CAShapeLayer layer];
            st.path = sdvFourPointStarPath(starRadii[i].doubleValue).CGPath;
            st.fillColor = starCols[i].CGColor;
            st.position = starPts[i].CGPointValue;
            [stage.layer addSublayer:st];
            [sLayers addObject:st];
        }
        _starLayers = sLayers;

        // Center Text Column
        UIStackView *midCol = mkVStack(3.5);

        UIStackView *badgeRow = mkHStack(6.0);
        UILabel *tagPill = mkBadgePill(SDVL(@"OFFICIAL DISCORD", @"DISCORD CHÍNH THỨC"), [UIColor colorWithWhite:1.0 alpha:0.17], rgb(0xE0E7FF), 9.5);

        UIView *livePill = [UIView new];
        livePill.backgroundColor = [rgb(0x052E16) colorWithAlphaComponent:0.52];
        livePill.layer.cornerRadius = 7.5;
        livePill.layer.cornerCurve = kCACornerCurveContinuous;
        livePill.layer.borderWidth = 0.75;
        livePill.layer.borderColor = [rgb(0x4ADE80) colorWithAlphaComponent:0.48].CGColor;
        UIStackView *liveInner = mkHStack(4.5);
        UIView *liveDotBox = [UIView new];
        liveDotBox.translatesAutoresizingMaskIntoConstraints = NO;
        [liveDotBox.widthAnchor constraintEqualToConstant:7.5].active = YES;
        [liveDotBox.heightAnchor constraintEqualToConstant:7.5].active = YES;

        _liveRadarRing = [CAShapeLayer layer];
        _liveRadarRing.path = [UIBezierPath bezierPathWithOvalInRect:CGRectMake(0.75, 0.75, 6.0, 6.0)].CGPath;
        _liveRadarRing.fillColor = rgb(0x4ADE80).CGColor;
        _liveRadarRing.frame = CGRectMake(0, 0, 7.5, 7.5);
        [liveDotBox.layer addSublayer:_liveRadarRing];

        UIView *liveCore = [[UIView alloc] initWithFrame:CGRectMake(0.75, 0.75, 6.0, 6.0)];
        liveCore.backgroundColor = rgb(0x22C55E);
        liveCore.layer.cornerRadius = 3.0;
        [liveDotBox addSubview:liveCore];

        _liveStatsLbl = mkLabel(SDVL(@"ONLINE", @"TRỰC TUYẾN"), 9.5, UIFontWeightBold, rgb(0x86EFAC));
        _liveStatsLbl.numberOfLines = 1;
        [liveInner addArrangedSubview:liveDotBox];
        [liveInner addArrangedSubview:_liveStatsLbl];
        [livePill addSubview:liveInner];
        pinInsets(liveInner, livePill, UIEdgeInsetsMake(2.5, 6.5, 2.5, 7.0));

        [badgeRow addArrangedSubview:tagPill];
        [badgeRow addArrangedSubview:livePill];
        [badgeRow addArrangedSubview:[UIView new]];

        UILabel *titleLbl = mkLabel(SDVL(@"Garden Launcher Community · Discord", @"Vườn Bách Thú 🦖 · Garden Launcher"), 15.0, UIFontWeightBold, UIColor.whiteColor);
        titleLbl.numberOfLines = 1;
        titleLbl.adjustsFontSizeToFitWidth = YES;
        titleLbl.minimumScaleFactor = 0.82;

        NSString *subText = customSubtitle.length
            ? customSubtitle
            : SDVL(@"Co-op lobbies, 1.6 mod packs, early releases & direct troubleshooting support.", @"Giao lưu Co-op, kho Mod & Việt hóa 1.6, nhận bản mới sớm & hỗ trợ trực tiếp.");
        UILabel *subLbl = mkLabel(subText, 12.0, UIFontWeightRegular, [UIColor colorWithWhite:1.0 alpha:0.90]);
        subLbl.numberOfLines = 2;

        [midCol addArrangedSubview:badgeRow];
        [midCol addArrangedSubview:titleLbl];
        [midCol addArrangedSubview:subLbl];

        // Right Glossy White CTA Pill ("Join ↗" / "Tham gia ↗")
        _ctaPill = [UIView new];
        _ctaPill.backgroundColor = UIColor.whiteColor;
        _ctaPill.layer.cornerRadius = 17.0;
        _ctaPill.layer.cornerCurve = kCACornerCurveContinuous;
        _ctaPill.translatesAutoresizingMaskIntoConstraints = NO;
        [_ctaPill.heightAnchor constraintEqualToConstant:34.0].active = YES;
        [_ctaPill setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
        [_ctaPill setContentCompressionResistancePriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];

        UIStackView *ctaRow = mkHStack(4.5);
        UILabel *ctaLbl = mkLabel(SDVL(@"Join", @"Tham gia"), 12.5, UIFontWeightBold, rgb(0x4338CA));
        ctaLbl.numberOfLines = 1;
        _ctaArrow = [[UIImageView alloc] initWithImage:sfIcon(@"arrow.up.right", 11.5, UIImageSymbolWeightBold)];
        _ctaArrow.tintColor = rgb(0x4F46E5);
        [ctaRow addArrangedSubview:ctaLbl];
        [ctaRow addArrangedSubview:_ctaArrow];
        [_ctaPill addSubview:ctaRow];
        pinInsets(ctaRow, _ctaPill, UIEdgeInsetsMake(6, 13, 6, 12));

        [mainRow addArrangedSubview:stage];
        [mainRow addArrangedSubview:midCol];
        [mainRow addArrangedSubview:_ctaPill];
        [self addSubview:mainRow];
        pinInsets(mainRow, self, UIEdgeInsetsMake(13, 14, 13, 14));

        [self updateStatsBadgeAnimated:NO];
        [NSNotificationCenter.defaultCenter addObserver:self selector:@selector(onStatsChanged:) name:kSDVDiscordStatsNotification object:nil];
        [NSNotificationCenter.defaultCenter addObserver:self selector:@selector(onAmbientPrefChanged:) name:kSDVAuroraPrefChangedNotification object:nil];
        [NSNotificationCenter.defaultCenter addObserver:self selector:@selector(onAmbientPrefChanged:) name:NSProcessInfoPowerStateDidChangeNotification object:nil];
        [NSNotificationCenter.defaultCenter addObserver:self selector:@selector(onAmbientPrefChanged:) name:UIAccessibilityReduceMotionStatusDidChangeNotification object:nil];
    }
    return self;
}

-(void)dealloc {
    [NSNotificationCenter.defaultCenter removeObserver:self];
}

-(void)stopHeroAnimations {
    [_auroraGrad removeAnimationForKey:@"sdvAuroraShift"];
    [_orbCyan removeAnimationForKey:@"sdvOrbDrift"];
    [_orbViolet removeAnimationForKey:@"sdvOrbDrift2"];
    [_sheenGrad removeAnimationForKey:@"sdvHeroSheen"];
    [_clydeView.layer removeAnimationForKey:@"sdvClydeFloat"];
    [_clydeView.layer removeAnimationForKey:@"sdvClydeRock"];
    for (CAShapeLayer *st in _starLayers) [st removeAnimationForKey:@"sdvTwinkle"];
    [_liveRadarRing removeAnimationForKey:@"sdvLiveRadar"];
    [_ctaArrow.layer removeAnimationForKey:@"sdvArrowNudge"];
}

-(void)onAmbientPrefChanged:(NSNotification *)n {
    (void)n;
    dispatch_async(dispatch_get_main_queue(), ^{
        if (self.window && !sdvShouldPauseAmbientEffects()) [self startHeroAnimations];
        else [self stopHeroAnimations];
    });
}

-(void)didMoveToWindow {
    [super didMoveToWindow];
    if (self.window) [self startHeroAnimations];
    else [self stopHeroAnimations];
}

-(void)layoutSubviews {
    [super layoutSubviews];
    CGFloat w = self.bounds.size.width;
    CGFloat h = self.bounds.size.height;
    [CATransaction begin];
    [CATransaction setDisableActions:YES];
    _auroraGrad.frame = self.bounds;
    _orbCyan.frame = CGRectMake(w - 140.0, -55.0, 210.0, 210.0);
    _orbViolet.frame = CGRectMake(-50.0, h - 115.0, 190.0, 190.0);
    _sheenGrad.frame = CGRectInset(self.bounds, -40.0, 0);
    [CATransaction commit];
}

-(void)onStatsChanged:(NSNotification *)n {
    (void)n;
    [self updateStatsBadgeAnimated:YES];
}

-(void)updateStatsBadgeAnimated:(BOOL)animated {
    NSInteger on = sdvDiscordOnlineCount();
    NSInteger mem = sdvDiscordMemberCount();
    NSString *txt = (on > 0 && mem > 0)
        ? [NSString stringWithFormat:SDVL(@"%ld ONLINE · %ld MEMBERS", @"%ld ONLINE · %ld THÀNH VIÊN"), (long)on, (long)mem]
        : ((on > 0) ? [NSString stringWithFormat:@"%ld ONLINE", (long)on] : SDVL(@"ONLINE 24/7", @"TRỰC TUYẾN 24/7"));
    if ([_liveStatsLbl.text isEqualToString:txt]) return;
    if (animated && !UIAccessibilityIsReduceMotionEnabled()) {
        [UIView transitionWithView:_liveStatsLbl duration:0.25 options:UIViewAnimationOptionTransitionCrossDissolve animations:^{
            self->_liveStatsLbl.text = txt;
        } completion:nil];
    } else {
        _liveStatsLbl.text = txt;
    }
}

-(void)startHeroAnimations {
    if (sdvShouldPauseAmbientEffects()) return;

    // 1. Slow breathing Aurora color/angle shift
    if (![_auroraGrad animationForKey:@"sdvAuroraShift"]) {
        CABasicAnimation *sp = [CABasicAnimation animationWithKeyPath:@"startPoint"];
        sp.fromValue = [NSValue valueWithCGPoint:CGPointMake(0.0, 0.0)];
        sp.toValue = [NSValue valueWithCGPoint:CGPointMake(0.25, 0.85)];
        CABasicAnimation *ep = [CABasicAnimation animationWithKeyPath:@"endPoint"];
        ep.fromValue = [NSValue valueWithCGPoint:CGPointMake(1.0, 1.0)];
        ep.toValue = [NSValue valueWithCGPoint:CGPointMake(0.80, 0.15)];
        CAAnimationGroup *ag = [CAAnimationGroup animation];
        ag.animations = @[sp, ep];
        ag.duration = 5.4;
        ag.autoreverses = YES;
        ag.repeatCount = HUGE_VALF;
        ag.timingFunction = [CAMediaTimingFunction functionWithName:kCAMediaTimingFunctionEaseInEaseOut];
        ag.removedOnCompletion = NO;
        [_auroraGrad addAnimation:ag forKey:@"sdvAuroraShift"];
    }

    // 2. Gentle ambient orb drift
    if (![_orbCyan animationForKey:@"sdvOrbDrift"]) {
        CABasicAnimation *dx = [CABasicAnimation animationWithKeyPath:@"transform.translation.x"];
        dx.fromValue = @(-18.0);
        dx.toValue = @(18.0);
        dx.duration = 4.6;
        dx.autoreverses = YES;
        dx.repeatCount = HUGE_VALF;
        dx.timingFunction = [CAMediaTimingFunction functionWithName:kCAMediaTimingFunctionEaseInEaseOut];
        dx.removedOnCompletion = NO;
        [_orbCyan addAnimation:dx forKey:@"sdvOrbDrift"];
    }
    if (![_orbViolet animationForKey:@"sdvOrbDrift2"]) {
        CABasicAnimation *dy = [CABasicAnimation animationWithKeyPath:@"transform.translation.x"];
        dy.fromValue = @(16.0);
        dy.toValue = @(-16.0);
        dy.duration = 5.2;
        dy.autoreverses = YES;
        dy.repeatCount = HUGE_VALF;
        dy.timingFunction = [CAMediaTimingFunction functionWithName:kCAMediaTimingFunctionEaseInEaseOut];
        dy.removedOnCompletion = NO;
        [_orbViolet addAnimation:dy forKey:@"sdvOrbDrift2"];
    }

    // 3. Holographic diagonal sheen sweep
    if (![_sheenGrad animationForKey:@"sdvHeroSheen"]) {
        CABasicAnimation *sh = [CABasicAnimation animationWithKeyPath:@"locations"];
        sh.fromValue = @[@(-0.75), @(-0.37), @(0.0)];
        sh.toValue = @[@(1.0), @(1.37), @(1.75)];
        sh.duration = 4.3;
        sh.repeatCount = HUGE_VALF;
        sh.removedOnCompletion = NO;
        [_sheenGrad addAnimation:sh forKey:@"sdvHeroSheen"];
    }

    // 4. Floating & gently rocking Clyde mascot
    if (![_clydeView.layer animationForKey:@"sdvClydeFloat"]) {
        CABasicAnimation *fl = [CABasicAnimation animationWithKeyPath:@"transform.translation.y"];
        fl.fromValue = @(-2.6);
        fl.toValue = @(2.6);
        fl.duration = 2.1;
        fl.autoreverses = YES;
        fl.repeatCount = HUGE_VALF;
        fl.timingFunction = [CAMediaTimingFunction functionWithName:kCAMediaTimingFunctionEaseInEaseOut];
        fl.removedOnCompletion = NO;
        [_clydeView.layer addAnimation:fl forKey:@"sdvClydeFloat"];

        CABasicAnimation *rk = [CABasicAnimation animationWithKeyPath:@"transform.rotation.z"];
        rk.fromValue = @(-0.065);
        rk.toValue = @(0.065);
        rk.duration = 2.9;
        rk.autoreverses = YES;
        rk.repeatCount = HUGE_VALF;
        rk.timingFunction = [CAMediaTimingFunction functionWithName:kCAMediaTimingFunctionEaseInEaseOut];
        rk.removedOnCompletion = NO;
        [_clydeView.layer addAnimation:rk forKey:@"sdvClydeRock"];
    }

    // 5. Staggered twinkling Stardew/Discord sparkle stars
    for (NSUInteger i = 0; i < _starLayers.count; i++) {
        CAShapeLayer *st = _starLayers[i];
        if ([st animationForKey:@"sdvTwinkle"]) continue;
        CAKeyframeAnimation *op = [CAKeyframeAnimation animationWithKeyPath:@"opacity"];
        op.values = @[@(0.18), @(1.0), @(0.25), @(0.92), @(0.18)];
        op.keyTimes = @[@(0.0), @(0.28), @(0.55), @(0.80), @(1.0)];

        CAKeyframeAnimation *sc = [CAKeyframeAnimation animationWithKeyPath:@"transform.scale"];
        sc.values = @[@(0.55), @(1.18), @(0.68), @(1.05), @(0.55)];
        sc.keyTimes = @[@(0.0), @(0.28), @(0.55), @(0.80), @(1.0)];

        CAAnimationGroup *tg = [CAAnimationGroup animation];
        tg.animations = @[op, sc];
        tg.duration = 2.8 + (double)i * 0.35;
        tg.timeOffset = (double)i * 0.65;
        tg.repeatCount = HUGE_VALF;
        tg.removedOnCompletion = NO;
        [st addAnimation:tg forKey:@"sdvTwinkle"];
    }

    // 6. Live emerald sonar ripple
    if (![_liveRadarRing animationForKey:@"sdvLiveRadar"]) {
        CABasicAnimation *sc = [CABasicAnimation animationWithKeyPath:@"transform.scale"];
        sc.fromValue = @(1.0);
        sc.toValue = @(2.5);
        CABasicAnimation *op = [CABasicAnimation animationWithKeyPath:@"opacity"];
        op.fromValue = @(0.85);
        op.toValue = @(0.0);
        CAAnimationGroup *rg = [CAAnimationGroup animation];
        rg.animations = @[sc, op];
        rg.duration = 1.8;
        rg.repeatCount = HUGE_VALF;
        rg.timingFunction = [CAMediaTimingFunction functionWithName:kCAMediaTimingFunctionEaseOut];
        rg.removedOnCompletion = NO;
        [_liveRadarRing addAnimation:rg forKey:@"sdvLiveRadar"];
    }

    // 7. Subtle diagonal arrow nudge on CTA pill
    if (![_ctaArrow.layer animationForKey:@"sdvArrowNudge"]) {
        CABasicAnimation *nx = [CABasicAnimation animationWithKeyPath:@"transform.translation.x"];
        nx.fromValue = @(0.0);
        nx.toValue = @(2.0);
        CABasicAnimation *ny = [CABasicAnimation animationWithKeyPath:@"transform.translation.y"];
        ny.fromValue = @(0.0);
        ny.toValue = @(-2.0);
        CAAnimationGroup *ng = [CAAnimationGroup animation];
        ng.animations = @[nx, ny];
        ng.duration = 0.95;
        ng.autoreverses = YES;
        ng.repeatCount = HUGE_VALF;
        ng.timingFunction = [CAMediaTimingFunction functionWithName:kCAMediaTimingFunctionEaseInEaseOut];
        ng.removedOnCompletion = NO;
        [_ctaArrow.layer addAnimation:ng forKey:@"sdvArrowNudge"];
    }
}

-(void)setHighlighted:(BOOL)highlighted {
    [super setHighlighted:highlighted];
    if (highlighted) {
        [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    }
    [UIView animateWithDuration:(highlighted ? 0.12 : 0.42)
                          delay:0
         usingSpringWithDamping:(highlighted ? 1.0 : 0.54)
          initialSpringVelocity:(highlighted ? 0.0 : 0.85)
                        options:UIViewAnimationOptionAllowUserInteraction | UIViewAnimationOptionBeginFromCurrentState
                     animations:^{
        self.transform = highlighted ? CGAffineTransformMakeScale(0.968, 0.968) : CGAffineTransformIdentity;
        self->_ctaPill.transform = highlighted ? CGAffineTransformMakeScale(0.93, 0.93) : CGAffineTransformIdentity;
        self.layer.borderColor = [UIColor colorWithWhite:1.0 alpha:(highlighted ? 0.58 : 0.26)].CGColor;
    } completion:nil];
}

-(void)playTapCelebration {
    if (!UIAccessibilityIsReduceMotionEnabled()) {
        CAKeyframeAnimation *spin = [CAKeyframeAnimation animationWithKeyPath:@"transform.rotation.z"];
        spin.values = @[@(0.0), @(-0.25), @(M_PI * 2.0)];
        spin.keyTimes = @[@(0.0), @(0.18), @(1.0)];
        spin.duration = 0.48;
        spin.timingFunction = [CAMediaTimingFunction functionWithName:kCAMediaTimingFunctionEaseInEaseOut];
        [_clydeView.layer addAnimation:spin forKey:@"sdvHeroSpin"];

        CAKeyframeAnimation *pop = [CAKeyframeAnimation animationWithKeyPath:@"transform.scale"];
        pop.values = @[@(1.0), @(1.20), @(0.94), @(1.0)];
        pop.keyTimes = @[@(0.0), @(0.32), @(0.70), @(1.0)];
        pop.duration = 0.44;
        [_mascotBox.layer addAnimation:pop forKey:@"sdvHeroPop"];

        CGPoint mascotCenter = [self convertPoint:CGPointMake(CGRectGetMidX(_mascotBox.bounds), CGRectGetMidY(_mascotBox.bounds)) fromView:_mascotBox];
        CGPoint ctaCenter = [self convertPoint:CGPointMake(CGRectGetMidX(_ctaPill.bounds), CGRectGetMidY(_ctaPill.bounds)) fromView:_ctaPill];
        sdvSpawnDiscordSparkleBurst(self, mascotCenter, 46.0);
        sdvSpawnDiscordSparkleBurst(self, ctaCenter, 38.0);
    }
}
@end

// ============================================================
// OFFLINE VISUAL MOD CONFIG.JSON EDITOR (GMCM Pre-Boot Editor)
// ============================================================
@interface SDVModConfigEditorController : UIViewController <UITextFieldDelegate>
@property(nonatomic, copy) NSString *modName;
@property(nonatomic, copy) NSString *configPath;
@property(nonatomic, copy) void (^onSaved)(void);
@end

@implementation SDVModConfigEditorController {
    NSMutableDictionary *_rootDict;
    UIScrollView *_scroll;
    UIStackView *_pane;
    UITextView *_rawTextView;
    BOOL _rawMode;
    NSMutableArray<NSDictionary *> *_fieldBindings; // @{@"dict", @"key", @"tf", @"isNumber"}
}

-(UIInterfaceOrientationMask)supportedInterfaceOrientations { return UIInterfaceOrientationMaskLandscape; }

-(void)viewDidLoad {
    [super viewDidLoad];
    self.view.backgroundColor = kBgCanvas;
    SDVAuroraCanvasView *aurora = [SDVAuroraCanvasView new];
    [self.view insertSubview:aurora atIndex:0];
    pinAll(aurora, self.view, 0);

    _fieldBindings = [NSMutableArray array];
    @try {
        NSData *raw = readFile(self.configPath);
        NSData *san = stripJson5ForIOS14(raw);
        id obj = [NSJSONSerialization JSONObjectWithData:san options:NSJSONReadingMutableContainers | NSJSONReadingMutableLeaves error:nil];
        if ([obj isKindOfClass:NSMutableDictionary.class]) {
            _rootDict = obj;
        }
    } @catch (NSException *ex) { }
    if (!_rootDict) {
        _rawMode = YES;
    }

    UILayoutGuide *safe = self.view.safeAreaLayoutGuide;
    UIVisualEffectView *bar = [[UIVisualEffectView alloc] initWithEffect:[UIBlurEffect effectWithStyle:UIBlurEffectStyleSystemChromeMaterial]];
    bar.translatesAutoresizingMaskIntoConstraints = NO;
    [self.view addSubview:bar];

    SDVAppleButton *closeBtn = mkIOSButton(SDVL(@"Close", @"Đóng"), @"xmark", kBgCardSubtle, kInkPrimary, 13, UIEdgeInsetsMake(6, 11, 6, 11));
    [closeBtn addTarget:self action:@selector(closeTapped) forControlEvents:UIControlEventTouchUpInside];

    UILabel *titleLbl = mkLabel([NSString stringWithFormat:@"%@ · %@", SDVL(@"Config", @"Cấu hình"), self.modName ?: @"config.json"], 15, UIFontWeightSemibold, kInkPrimary);
    titleLbl.lineBreakMode = NSLineBreakByTruncatingTail;

    SDVFeatureInfoButton *cfgInfo = mkFeatureInfoButton(
        SDVL(@"Offline Mod Config Editor", @"Trình sửa config.json"),
        SDVL(@"Edit mod config.json visually or as raw JSON directly inside Garden Launcher without needing in-game GMCM.", @"Chỉnh trực tiếp tệp config.json của Mod dưới dạng trực quan hoặc JSON thô ngay trong Launcher mà không cần GMCM."),
        @"slider.horizontal.3", kTintBlue);

    SDVAppleButton *modeBtn = mkIOSButton(_rawMode ? SDVL(@"Visual", @"Trực quan") : SDVL(@"Raw JSON", @"JSON thô"), @"curlybraces", [kTintPurple colorWithAlphaComponent:0.14], kTintPurple, 12.5, UIEdgeInsetsMake(6, 10, 6, 10));
    [modeBtn addTarget:self action:@selector(toggleModeTapped:) forControlEvents:UIControlEventTouchUpInside];

    SDVAppleButton *saveBtn = mkIOSButton(SDVL(@"Save", @"Lưu"), @"checkmark.circle.fill", kTintGreen, UIColor.whiteColor, 13, UIEdgeInsetsMake(6, 12, 6, 12));
    [saveBtn addTarget:self action:@selector(saveTapped) forControlEvents:UIControlEventTouchUpInside];

    UIStackView *barRow = mkHStack(8);
    [barRow addArrangedSubview:closeBtn];
    [barRow addArrangedSubview:titleLbl];
    [barRow addArrangedSubview:cfgInfo];
    [barRow addArrangedSubview:[UIView new]];
    if (_rootDict) [barRow addArrangedSubview:modeBtn];
    [barRow addArrangedSubview:saveBtn];
    [bar.contentView addSubview:barRow];
    pinInsets(barRow, bar.contentView, UIEdgeInsetsMake(0, 14, 0, 14));

    _scroll = [UIScrollView new];
    _scroll.alwaysBounceVertical = YES;
    _scroll.keyboardDismissMode = UIScrollViewKeyboardDismissModeInteractive;
    _scroll.translatesAutoresizingMaskIntoConstraints = NO;
    [self.view addSubview:_scroll];

    _pane = mkVStack(10);
    _pane.translatesAutoresizingMaskIntoConstraints = NO;
    [_scroll addSubview:_pane];

    [NSLayoutConstraint activateConstraints:@[
        [bar.leadingAnchor constraintEqualToAnchor:self.view.leadingAnchor],
        [bar.trailingAnchor constraintEqualToAnchor:self.view.trailingAnchor],
        [bar.topAnchor constraintEqualToAnchor:self.view.topAnchor],
        [bar.bottomAnchor constraintEqualToAnchor:safe.topAnchor constant:46],

        [_scroll.leadingAnchor constraintEqualToAnchor:safe.leadingAnchor],
        [_scroll.trailingAnchor constraintEqualToAnchor:safe.trailingAnchor],
        [_scroll.topAnchor constraintEqualToAnchor:bar.bottomAnchor],
        [_scroll.bottomAnchor constraintEqualToAnchor:self.view.bottomAnchor],

        [_pane.leadingAnchor constraintEqualToAnchor:_scroll.contentLayoutGuide.leadingAnchor constant:16],
        [_pane.trailingAnchor constraintEqualToAnchor:_scroll.contentLayoutGuide.trailingAnchor constant:-16],
        [_pane.topAnchor constraintEqualToAnchor:_scroll.contentLayoutGuide.topAnchor constant:12],
        [_pane.bottomAnchor constraintEqualToAnchor:_scroll.contentLayoutGuide.bottomAnchor constant:-24],
        [_pane.widthAnchor constraintEqualToAnchor:_scroll.frameLayoutGuide.widthAnchor constant:-32]
    ]];

    [self rebuildBody];
}

-(void)syncTextFieldsIntoDict {
    for (NSDictionary *b in _fieldBindings) {
        NSMutableDictionary *d = b[@"dict"];
        NSString *k = b[@"key"];
        UITextField *tf = b[@"tf"];
        BOOL isNum = [b[@"isNumber"] boolValue];
        BOOL isNull = [b[@"isNull"] boolValue];
        NSString *txt = [tf.text stringByTrimmingCharactersInSet:NSCharacterSet.whitespaceAndNewlineCharacterSet] ?: @"";
        if (isNull) {
            if (!txt.length || [txt caseInsensitiveCompare:@"null"] == NSOrderedSame) {
                d[k] = NSNull.null;
            } else {
                d[k] = txt;
            }
        } else if (isNum) {
            NSString *norm = [txt stringByReplacingOccurrencesOfString:@"," withString:@"."];
            NSScanner *sc = [NSScanner scannerWithString:norm];
            sc.locale = [NSLocale localeWithLocaleIdentifier:@"en_US_POSIX"];
            BOOL isFloaty = ([norm containsString:@"."] || [norm containsString:@"e"] || [norm containsString:@"E"]);
            if (isFloaty) {
                double dv = 0.0;
                if ([sc scanDouble:&dv] && sc.isAtEnd && isfinite(dv)) d[k] = @(dv);
                else if (b[@"orig"]) d[k] = b[@"orig"];
            } else {
                long long lv = 0;
                if ([sc scanLongLong:&lv] && sc.isAtEnd) d[k] = @(lv);
                else if (b[@"orig"]) d[k] = b[@"orig"];
            }
        } else {
            d[k] = txt;
        }
    }
}

-(void)rebuildBody {
    for (UIView *v in [_pane.arrangedSubviews copy]) {
        [_pane removeArrangedSubview:v];
        [v removeFromSuperview];
    }
    [_fieldBindings removeAllObjects];
    _rawTextView = nil;

    if (_rawMode || !_rootDict) {
        NSString *pretty = @"";
        if (_rootDict && [NSJSONSerialization isValidJSONObject:_rootDict]) {
            NSData *pd = [NSJSONSerialization dataWithJSONObject:_rootDict options:NSJSONWritingPrettyPrinted error:nil];
            pretty = pd ? [[NSString alloc] initWithData:pd encoding:NSUTF8StringEncoding] : @"";
        }
        if (!pretty.length) {
            pretty = [NSString stringWithContentsOfFile:self.configPath encoding:NSUTF8StringEncoding error:nil] ?: @"{}";
        }
        UITextView *tv = [UITextView new];
        tv.font = [UIFont monospacedSystemFontOfSize:12.5 weight:UIFontWeightRegular];
        tv.backgroundColor = rgb(0x0F172A);
        tv.textColor = rgb(0xE2E8F0);
        tv.layer.cornerRadius = 12;
        tv.textContainerInset = UIEdgeInsetsMake(12, 12, 12, 12);
        tv.autocorrectionType = UITextAutocorrectionTypeNo;
        tv.autocapitalizationType = UITextAutocapitalizationTypeNone;
        tv.spellCheckingType = UITextSpellCheckingTypeNo;
        tv.smartQuotesType = UITextSmartQuotesTypeNo;
        tv.smartDashesType = UITextSmartDashesTypeNo;
        tv.smartInsertDeleteType = UITextSmartInsertDeleteTypeNo;
        tv.text = pretty;
        [tv.heightAnchor constraintEqualToConstant:MAX(240.0, self.view.bounds.size.height - 110.0)].active = YES;
        _rawTextView = tv;
        [_pane addArrangedSubview:tv];
        return;
    }

    [self appendRowsForDict:_rootDict sectionTitle:SDVL(@"Settings", @"Thiết lập chính")];
}

-(void)appendRowsForDict:(NSMutableDictionary *)dict sectionTitle:(NSString *)secTitle {
    NSArray<NSString *> *keys = [[dict allKeys] sortedArrayUsingSelector:@selector(localizedCaseInsensitiveCompare:)];
    NSMutableArray<UIView *> *scalarRows = [NSMutableArray array];
    NSMutableArray<NSString *> *subDictKeys = [NSMutableArray array];

    for (NSString *k in keys) {
        id val = dict[k];
        if ([val isKindOfClass:NSMutableDictionary.class]) {
            [subDictKeys addObject:k];
            continue;
        }
        if ([val isKindOfClass:NSArray.class]) {
            UIStackView *r = mkHStack(8);
            [r addArrangedSubview:mkLabel(k, 13.5, UIFontWeightMedium, kInkPrimary)];
            [r addArrangedSubview:[UIView new]];
            [r addArrangedSubview:mkBadgePill([NSString stringWithFormat:SDVL(@"List (%lu · Raw JSON)", @"Danh sách (%lu · JSON thô)"), (unsigned long)[(NSArray *)val count]], kBgCardSubtle, kInkSecondary, 11)];
            [scalarRows addObject:r];
            continue;
        }
        if ([val isKindOfClass:NSNumber.class] && CFGetTypeID((__bridge CFTypeRef)val) == CFBooleanGetTypeID()) {
            UIStackView *r = mkHStack(10);
            [r addArrangedSubview:mkLabel(k, 13.5, UIFontWeightMedium, kInkPrimary)];
            [r addArrangedSubview:[UIView new]];
            UISwitch *sw = [UISwitch new];
            sw.on = [val boolValue];
            sw.onTintColor = kTintGreen;
            sw.transform = CGAffineTransformMakeScale(0.86, 0.86);
            sw.accessibilityIdentifier = k;
            objc_setAssociatedObject(sw, "cfgDict", dict, OBJC_ASSOCIATION_RETAIN_NONATOMIC);
            [sw addTarget:self action:@selector(boolSwitchChanged:) forControlEvents:UIControlEventValueChanged];
            [r addArrangedSubview:sw];
            [scalarRows addObject:r];
            continue;
        }
        BOOL isNull = [val isKindOfClass:NSNull.class];
        BOOL isNum = (!isNull && [val isKindOfClass:NSNumber.class]);
        UIStackView *r = mkHStack(8);
        UILabel *kl = mkLabel(k, 13.5, UIFontWeightMedium, kInkPrimary);
        kl.numberOfLines = 1;
        [r addArrangedSubview:kl];
        [r addArrangedSubview:[UIView new]];

        UITextField *tf = [UITextField new];
        tf.text = isNull ? @"" : ([val description] ?: @"");
        if (isNull) tf.placeholder = @"null";
        tf.font = iosMonoDigits(13, UIFontWeightSemibold);
        tf.textColor = kTintBlue;
        tf.textAlignment = NSTextAlignmentRight;
        tf.backgroundColor = kBgCardSubtle;
        tf.layer.cornerRadius = 7;
        tf.returnKeyType = UIReturnKeyDone;
        tf.autocorrectionType = UITextAutocorrectionTypeNo;
        tf.autocapitalizationType = UITextAutocapitalizationTypeNone;
        tf.smartQuotesType = UITextSmartQuotesTypeNo;
        tf.smartDashesType = UITextSmartDashesTypeNo;
        tf.keyboardType = isNum ? UIKeyboardTypeNumbersAndPunctuation : UIKeyboardTypeDefault;
        tf.delegate = self;
        tf.translatesAutoresizingMaskIntoConstraints = NO;
        [tf.widthAnchor constraintEqualToConstant:isNum ? 110 : 170].active = YES;
        [tf.heightAnchor constraintEqualToConstant:30].active = YES;
        [r addArrangedSubview:tf];

        [_fieldBindings addObject:@{@"dict": dict, @"key": k, @"tf": tf, @"isNumber": @(isNum), @"isNull": @(isNull), @"orig": val ?: NSNull.null}];
        [scalarRows addObject:r];
    }

    if (scalarRows.count) {
        [_pane addArrangedSubview:mkSectionTitle(secTitle)];
        [_pane addArrangedSubview:mkGroupedRows(scalarRows, 14)];
    }
    for (NSString *sk in subDictKeys) {
        NSMutableDictionary *sub = dict[sk];
        if ([sub isKindOfClass:NSMutableDictionary.class]) {
            [self appendRowsForDict:sub sectionTitle:sk];
        }
    }
}

-(void)boolSwitchChanged:(UISwitch *)sw {
    NSMutableDictionary *d = objc_getAssociatedObject(sw, "cfgDict");
    NSString *k = sw.accessibilityIdentifier;
    if (d && k.length) {
        d[k] = sw.isOn ? @YES : @NO;
    }
}

-(BOOL)textFieldShouldReturn:(UITextField *)textField {
    [textField resignFirstResponder];
    return YES;
}

-(void)toggleModeTapped:(SDVAppleButton *)btn {
    [self.view endEditing:YES];
    if (_rawMode) {
        NSData *d = [(_rawTextView.text ?: @"") dataUsingEncoding:NSUTF8StringEncoding];
        NSData *san = stripJson5ForIOS14(d);
        NSError *je = nil;
        id obj = san ? [NSJSONSerialization JSONObjectWithData:san options:NSJSONReadingMutableContainers | NSJSONReadingMutableLeaves error:&je] : nil;
        if (![obj isKindOfClass:NSMutableDictionary.class]) {
            UIAlertController *a = [UIAlertController alertControllerWithTitle:SDVL(@"Invalid JSON", @"JSON không hợp lệ") message:je.localizedDescription ?: SDVL(@"Check commas or quotes.", @"Kiểm tra lại dấu phẩy hoặc ngoặc kép.") preferredStyle:UIAlertControllerStyleAlert];
            [a addAction:[UIAlertAction actionWithTitle:SDVL(@"Close", @"Đóng") style:UIAlertActionStyleCancel handler:nil]];
            [self presentViewController:a animated:YES completion:nil];
            return;
        }
        _rootDict = obj;
        _rawMode = NO;
        [btn setTitle:SDVL(@"Raw JSON", @"JSON thô") forState:UIControlStateNormal];
    } else {
        [self syncTextFieldsIntoDict];
        _rawMode = YES;
        [btn setTitle:SDVL(@"Visual", @"Trực quan") forState:UIControlStateNormal];
    }
    [self rebuildBody];
}

-(void)saveTapped {
    [self.view endEditing:YES];
    NSData *outData = nil;
    if (_rawMode && _rawTextView) {
        NSData *raw = [(_rawTextView.text ?: @"") dataUsingEncoding:NSUTF8StringEncoding];
        NSData *san = stripJson5ForIOS14(raw);
        NSError *je = nil;
        id parsed = san ? [NSJSONSerialization JSONObjectWithData:san options:0 error:&je] : nil;
        if (!parsed || ![NSJSONSerialization isValidJSONObject:parsed]) {
            UIAlertController *a = [UIAlertController alertControllerWithTitle:SDVL(@"JSON Syntax Error", @"Lỗi cú pháp JSON") message:je.localizedDescription ?: SDVL(@"config.json must be a valid JSON object ({ ... }).", @"Tệp config.json phải là đối tượng JSON hợp lệ ({ ... }).") preferredStyle:UIAlertControllerStyleAlert];
            [a addAction:[UIAlertAction actionWithTitle:SDVL(@"Close", @"Đóng") style:UIAlertActionStyleCancel handler:nil]];
            [self presentViewController:a animated:YES completion:nil];
            return;
        }
        outData = [NSJSONSerialization dataWithJSONObject:parsed options:NSJSONWritingPrettyPrinted error:nil];
    } else if (_rootDict) {
        [self syncTextFieldsIntoDict];
        if ([NSJSONSerialization isValidJSONObject:_rootDict]) {
            outData = [NSJSONSerialization dataWithJSONObject:_rootDict options:NSJSONWritingPrettyPrinted error:nil];
        } else {
            UIAlertController *a = [UIAlertController alertControllerWithTitle:SDVL(@"Invalid Value", @"Giá trị không hợp lệ") message:SDVL(@"A numeric field is outside valid JSON range.", @"Một trường số vượt giới hạn JSON hợp lệ.") preferredStyle:UIAlertControllerStyleAlert];
            [a addAction:[UIAlertAction actionWithTitle:SDVL(@"Close", @"Đóng") style:UIAlertActionStyleCancel handler:nil]];
            [self presentViewController:a animated:YES completion:nil];
            return;
        }
    }
    if (!outData.length) return;
    @try {
        writeFile(outData, self.configPath);
        [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeSuccess];
        if (self.onSaved) self.onSaved();
        [self dismissViewControllerAnimated:YES completion:nil];
    } @catch (NSException *ex) {
        UIAlertController *a = [UIAlertController alertControllerWithTitle:SDVL(@"Save Failed", @"Không lưu được") message:ex.reason ?: SDVL(@"Could not write file.", @"Lỗi ghi tệp.") preferredStyle:UIAlertControllerStyleAlert];
        [a addAction:[UIAlertAction actionWithTitle:SDVL(@"Close", @"Đóng") style:UIAlertActionStyleCancel handler:nil]];
        [self presentViewController:a animated:YES completion:nil];
    }
}

-(void)closeTapped {
    [self dismissViewControllerAnimated:YES completion:nil];
}
@end

#ifdef GARDEN_IN_GAME
#define Home SDVGardenManagerController
#endif

@interface Home : UIViewController <UIDocumentPickerDelegate>
#ifdef GARDEN_IN_GAME
@property(nonatomic, copy) void (^onRequestLiveMenuBarMode)(void);
@property(nonatomic, copy) void (^onRequestClose)(void);
#endif
@end

@implementation Home {
    UIVisualEffectView *_sidebar;
    UIStackView *_sidebarTabs;
    UILabel *_statusLabel;
    UILabel *_navTitleLabel;
    UIScrollView *_scroll;
    UIStackView *_pane;
    SDVBugReportViewController *_bugTabVC;
    UIView *_veil;

    // 0 = Cài Mod, 1 = Thư viện, 2 = File Save, 3 = Hiệu năng & Nút, 4 = Co-op LAN, 5 = Hướng dẫn, 6 = Báo lỗi, 7 = Credit
    NSInteger _tab;
    NSInteger _uiSubTab; // 0 = Menu Bar, 1 = Nút & Joystick, 2 = Bảng SET/MODS
    NSArray<SDVAppleButton *> *_tabButtons;
    UIView *_creditCard;

    NSURL *_root;
    NSString *_stage;
    NSMutableArray<NSString *> *_stagedFiles;
    NSInteger _nextPkgIdx;
    BOOL _appendPick;
    NSString *_last;
    NSString *_message;
    BOOL _messageIsError;
    NSDictionary *_plan;
    NSDictionary *_library;
    NSArray<NSDictionary *> *_catalog;
    NSArray<NSDictionary *> *_modIssues;
    NSArray<NSDictionary *> *_savesList;
    NSArray *_prefs;
    NSMutableDictionary *_translations;
    BOOL _choosingFolder;
    BOOL _importingGameData;
    BOOL _importingSave;

    // Live UI Studio refs
    SDVUiConfig *_uiCfg;
    SDVMobileCtrlConfig *_mobileCfg;
    SDVMenuBarPreviewView *_preview;
    UILabel *_lblPreviewMeta;
    NSMutableDictionary<NSNumber *, UILabel *> *_sliderLabels;
    NSArray<SDVAppleButton *> *_presetButtons;
    NSTimeInterval _lastLiveSave;

    // Live RAM Monitor refs
    UILabel *_ramHeadlineLbl;
    UILabel *_ramDetailLbl;
    UIView *_ramBarTrack;
    UIView *_ramBarFill;
    NSLayoutConstraint *_ramBarFillW;
    NSTimer *_ramUiTimer;
    BOOL _showPcKeyPicker;
    BOOL _tbAutoEnabledBySlider;
    NSInteger _ctrlSectionTab; // 0=Điều khiển, 1=Giao diện, 2=Phím PC, 3=Hiệu năng

    // Live SMAPI / Engine Console Log tab refs
    NSInteger _consoleSource; // 0=SMAPI, 1=Engine, 2=Boot
    NSInteger _consoleFilter; // 0=All, 1=Warn+Err, 2=Info+Warn+Err
    BOOL _consoleAutoScroll;
    BOOL _consolePaused;
    UITextView *_consoleTextView;
    UILabel *_consoleMetaLbl;
    SDVAppleButton *_consoleLiveBtn;
    SDVAppleButton *_consoleScrollBtn;
    NSTimer *_consoleTimer;
    long long _consoleLastSize;
    time_t _consoleLastMtime;
    NSString *_consoleRawCache;
    UILabel *_verPillLabel;
    SDVAppleButton *_langPillBtn;
    UILabel *_sidebarHintLbl;
    SDVAppleButton *_closeBtn;
    NSArray<UILabel *> *_sidebarGroupLabels;
    BOOL _presentedLangWelcome;

    // Library Search/Filter & QuickSave Browser state
    NSString *_modSearchQuery;
    NSInteger _modFilterMode; // 0=All, 1=Enabled, 2=Disabled
    NSArray<NSDictionary *> *_quickSlotsList;

    // v2.0.3 Custom HUD Studio, Animated Sidebar Badges & Donate Tab state
    SDVCustomHudPreviewView *_hudPreview;
    UILabel *_hudPreviewMetaLbl;
    NSMutableDictionary<NSNumber *, SDVAnimatedIconBadge *> *_sidebarBadges;
    NSMutableDictionary<NSNumber *, UILabel *> *_sidebarTitles;
    UIImage *_cachedDonateQR;
    UIView *_consoleLiveDot;
}

-(void)dealloc {
    [NSNotificationCenter.defaultCenter removeObserver:self];
    [_ramUiTimer invalidate];
    _ramUiTimer = nil;
    [_consoleTimer invalidate];
    _consoleTimer = nil;
}

-(void)viewWillAppear:(BOOL)animated {
    [super viewWillAppear:animated];
    if (_root.path.length) {
        sdvMarkHotPatchBootSucceeded(_root.path);
        _uiCfg = [SDVUiConfig loadFromDocuments:_root.path];
        _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
        _savesList = sdvListSaves(_root.path);
        if (_pane) [self renderAll:NO];
    }
}

-(void)viewDidAppear:(BOOL)animated {
    [super viewDidAppear:animated];
    if (!_presentedLangWelcome && sdvNeedsFirstLaunchLanguagePicker() && !self.presentedViewController) {
        _presentedLangWelcome = YES;
        SDVLanguageWelcomeViewController *wvc = [SDVLanguageWelcomeViewController new];
        wvc.modalPresentationStyle = UIModalPresentationOverFullScreen;
        wvc.modalTransitionStyle = UIModalTransitionStyleCrossDissolve;
        __weak typeof(self) weakSelf = self;
        wvc.onComplete = ^(NSString *selectedLang) {
            (void)selectedLang;
            __strong typeof(weakSelf) s = weakSelf;
            if (!s) return;
            [s renderAll:YES];
        };
        [self presentViewController:wvc animated:YES completion:nil];
    }
}

-(void)viewWillDisappear:(BOOL)animated {
    [super viewWillDisappear:animated];
    [_ramUiTimer invalidate];
    _ramUiTimer = nil;
    [_consoleTimer invalidate];
    _consoleTimer = nil;
}

-(void)onLanguageChanged:(NSNotification *)n {
    (void)n;
    if (!self.isViewLoaded || !_pane) return;
    [self updateSidebarChrome];
    if (_bugTabVC && [_bugTabVC respondsToSelector:@selector(applyCurrentLanguage)]) {
        [_bugTabVC performSelector:@selector(applyCurrentLanguage)];
    }
    if (_tab != 6) {
        [self renderAll:YES];
    }
}

-(void)toggleLanguagePillTapped {
    NSString *next = sdvIsVietnamese() ? @"en" : @"vi";
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    sdvSetLauncherLanguage(next, YES);
}

-(BOOL)prefersStatusBarHidden { return YES; }
-(BOOL)prefersHomeIndicatorAutoHidden { return NO; }
-(UIRectEdge)preferredScreenEdgesDeferringSystemGestures { return UIRectEdgeAll; }

#ifdef GARDEN_IN_GAME
-(UIInterfaceOrientationMask)supportedInterfaceOrientations {
    return UIInterfaceOrientationMaskLandscape;
}
#endif

-(void)presentSafely:(UIViewController *)vc {
    if (vc.popoverPresentationController) {
        vc.popoverPresentationController.sourceView = self.view;
        CGRect b = self.view.bounds;
        vc.popoverPresentationController.sourceRect = CGRectMake(CGRectGetMidX(b), CGRectGetMidY(b), 1, 1);
        vc.popoverPresentationController.permittedArrowDirections = (UIPopoverArrowDirection)0;
    }
    [self presentViewController:vc animated:YES completion:nil];
}

-(void)viewDidLoad {
    [super viewDidLoad];
    self.view.backgroundColor = kBgCanvas;
    self.overrideUserInterfaceStyle = UIUserInterfaceStyleUnspecified; // Follow iOS system Light/Dark Mode!

    _stage = join(NSTemporaryDirectory(), @"ModGardenBatch");
    _stagedFiles = [NSMutableArray array];
    _sliderLabels = [NSMutableDictionary dictionary];
    sdvRemoveItemQuiet(_stage);

#ifdef GARDEN_IN_GAME
    _root = [fm() URLsForDirectory:NSDocumentDirectory inDomains:NSUserDomainMask].firstObject;
#else
    NSData *bm = [NSUserDefaults.standardUserDefaults dataForKey:@"gameFolder"];
    if (bm) {
        BOOL stale = NO;
        _root = [NSURL URLByResolvingBookmarkData:bm options:0 relativeToURL:nil bookmarkDataIsStale:&stale error:nil];
    }
#endif
    if (_root.path.length) sdvMarkHotPatchBootSucceeded(_root.path);
    _uiCfg = [SDVUiConfig loadFromDocuments:_root.path];
    _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
    _savesList = sdvListSaves(_root.path);
    _tab = 0;
    _uiSubTab = 0;
    _consoleSource = 0;
    _consoleFilter = 0;
    _consoleAutoScroll = YES;
    _consolePaused = NO;

    [self buildShell];
    [NSNotificationCenter.defaultCenter addObserver:self selector:@selector(onLauncherUpdateNotification:) name:kSDVUpdateNotification object:nil];
    [NSNotificationCenter.defaultCenter addObserver:self selector:@selector(onLanguageChanged:) name:kSDVLanguageDidChangeNotif object:nil];
    sdvCheckLauncherUpdate(NO, nil);
    sdvRefreshDiscordLiveStats(NO);
    [self renderAll:NO];
#ifdef GARDEN_IN_GAME
    if (_root && [gameDataStatus(_root.path)[@"ready"] boolValue]) [self refresh];
#else
    if (_root) [self refresh];
#endif
}

-(void)buildShell {
    UILayoutGuide *safe = self.view.safeAreaLayoutGuide;

    // Full-menu living Aurora backdrop spanning behind Sidebar, Top Header, Scroll Canvas & Bug Report tab
    SDVAuroraCanvasView *auroraBg = [SDVAuroraCanvasView new];
    [self.view insertSubview:auroraBg atIndex:0];
    pinAll(auroraBg, self.view, 0);

    // Translucent Apple Split-View Sidebar (iOS 14–27+ adaptive material / Liquid Glass)
    _sidebar = [[UIVisualEffectView alloc] initWithEffect:[UIBlurEffect effectWithStyle:UIBlurEffectStyleSystemChromeMaterial]];
    _sidebar.translatesAutoresizingMaskIntoConstraints = NO;
    [self.view addSubview:_sidebar];

    UIView *divider = [UIView new];
    divider.backgroundColor = sdvDynamicAuroraCardBorder();
    divider.translatesAutoresizingMaskIntoConstraints = NO;
    [self.view addSubview:divider];

    // Native Apple Top Navigation Header Bar above detail pane
    UIVisualEffectView *topBar = [[UIVisualEffectView alloc] initWithEffect:[UIBlurEffect effectWithStyle:UIBlurEffectStyleSystemChromeMaterial]];
    topBar.translatesAutoresizingMaskIntoConstraints = NO;
    [self.view addSubview:topBar];

    UIView *topSep = mkHairline();
    topSep.backgroundColor = sdvDynamicAuroraCardBorder();
    [topBar.contentView addSubview:topSep];
    [NSLayoutConstraint activateConstraints:@[
        [topSep.leadingAnchor constraintEqualToAnchor:topBar.contentView.leadingAnchor],
        [topSep.trailingAnchor constraintEqualToAnchor:topBar.contentView.trailingAnchor],
        [topSep.bottomAnchor constraintEqualToAnchor:topBar.contentView.bottomAnchor]
    ]];

    UIStackView *topBarRow = mkHStack(7);
    _navTitleLabel = mkLabel(@"Mods", 17, UIFontWeightSemibold, kInkPrimary);
    _navTitleLabel.numberOfLines = 1;
    [topBarRow addArrangedSubview:_navTitleLabel];
    [topBarRow addArrangedSubview:[UIView new]];

    _langPillBtn = mkIOSButton(@"EN", @"globe", kBgCardSubtle, kInkPrimary, 11.5, UIEdgeInsetsMake(4.5, 9, 4.5, 9));
    _langPillBtn.layer.cornerRadius = 11.0;
    [_langPillBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
    [_langPillBtn addTarget:self action:@selector(toggleLanguagePillTapped) forControlEvents:UIControlEventTouchUpInside];
    [topBarRow addArrangedSubview:_langPillBtn];

    SDVDiscordPillControl *discordTopPill = [SDVDiscordPillControl new];
    [discordTopPill addTarget:self action:@selector(openDiscordServerTapped:) forControlEvents:UIControlEventTouchUpInside];
    [topBarRow addArrangedSubview:discordTopPill];

    _verPillLabel = mkBadgePill(@"v" kSDVAppVersion, [kTintBlue colorWithAlphaComponent:0.12], kTintBlue, 11);
    [topBarRow addArrangedSubview:_verPillLabel];
    [topBar.contentView addSubview:topBarRow];
    pinInsets(topBarRow, topBar.contentView, UIEdgeInsetsMake(0, 16, 0, 14));

    _scroll = [UIScrollView new];
    _scroll.backgroundColor = UIColor.clearColor;
    _scroll.alwaysBounceVertical = YES;
    _scroll.showsVerticalScrollIndicator = YES;
    _scroll.translatesAutoresizingMaskIntoConstraints = NO;
    [self.view addSubview:_scroll];

    _pane = mkVStack(12);
    _pane.translatesAutoresizingMaskIntoConstraints = NO;
    [_scroll addSubview:_pane];

    // Embedded dedicated Bug Report tab (Tab 6)
    _bugTabVC = [SDVBugReportViewController new];
    _bugTabVC.embeddedInTab = YES;
    _bugTabVC.docsPath = _root.path ?: [fm() URLsForDirectory:NSDocumentDirectory inDomains:NSUserDomainMask].firstObject.path;
    [self addChildViewController:_bugTabVC];
    _bugTabVC.view.translatesAutoresizingMaskIntoConstraints = NO;
    _bugTabVC.view.hidden = YES;
    [self.view addSubview:_bugTabVC.view];
    [_bugTabVC didMoveToParentViewController:self];

    CGFloat sideW = 198.0;

    [NSLayoutConstraint activateConstraints:@[
        [_sidebar.leadingAnchor constraintEqualToAnchor:self.view.leadingAnchor],
        [_sidebar.topAnchor constraintEqualToAnchor:self.view.topAnchor],
        [_sidebar.bottomAnchor constraintEqualToAnchor:self.view.bottomAnchor],
        [_sidebar.trailingAnchor constraintEqualToAnchor:safe.leadingAnchor constant:sideW],

        [divider.leadingAnchor constraintEqualToAnchor:_sidebar.trailingAnchor],
        [divider.topAnchor constraintEqualToAnchor:self.view.topAnchor],
        [divider.bottomAnchor constraintEqualToAnchor:self.view.bottomAnchor],
        [divider.widthAnchor constraintEqualToConstant:0.5],

        [topBar.leadingAnchor constraintEqualToAnchor:divider.trailingAnchor],
        [topBar.trailingAnchor constraintEqualToAnchor:self.view.trailingAnchor],
        [topBar.topAnchor constraintEqualToAnchor:self.view.topAnchor],
        [topBar.bottomAnchor constraintEqualToAnchor:safe.topAnchor constant:44],

        [_scroll.leadingAnchor constraintEqualToAnchor:divider.trailingAnchor],
        [_scroll.trailingAnchor constraintEqualToAnchor:safe.trailingAnchor],
        [_scroll.topAnchor constraintEqualToAnchor:topBar.bottomAnchor],
        [_scroll.bottomAnchor constraintEqualToAnchor:self.view.bottomAnchor],

        [_bugTabVC.view.leadingAnchor constraintEqualToAnchor:divider.trailingAnchor],
        [_bugTabVC.view.trailingAnchor constraintEqualToAnchor:safe.trailingAnchor],
        [_bugTabVC.view.topAnchor constraintEqualToAnchor:topBar.bottomAnchor],
        [_bugTabVC.view.bottomAnchor constraintEqualToAnchor:self.view.bottomAnchor],

        [_pane.leadingAnchor constraintEqualToAnchor:_scroll.contentLayoutGuide.leadingAnchor constant:16],
        [_pane.trailingAnchor constraintEqualToAnchor:_scroll.contentLayoutGuide.trailingAnchor constant:-16],
        [_pane.topAnchor constraintEqualToAnchor:_scroll.contentLayoutGuide.topAnchor constant:12],
        [_pane.bottomAnchor constraintEqualToAnchor:_scroll.contentLayoutGuide.bottomAnchor constant:-22],
        [_pane.widthAnchor constraintEqualToAnchor:_scroll.frameLayoutGuide.widthAnchor constant:-32]
    ]];

    UIStackView *sideStack = mkVStack(8);
    sideStack.translatesAutoresizingMaskIntoConstraints = NO;
    [_sidebar.contentView addSubview:sideStack];
    [NSLayoutConstraint activateConstraints:@[
        [sideStack.leadingAnchor constraintEqualToAnchor:safe.leadingAnchor constant:10],
        [sideStack.trailingAnchor constraintEqualToAnchor:_sidebar.contentView.trailingAnchor constant:-10],
        [sideStack.topAnchor constraintEqualToAnchor:safe.topAnchor constant:10],
        [sideStack.bottomAnchor constraintEqualToAnchor:safe.bottomAnchor constant:-10]
    ]];

    // Native Apple App Brand Header with subtle emerald ambient glow
    UIStackView *brandRow = mkHStack(9);
    UIImage *appIconImg = [UIImage imageNamed:@"AppIcon60x60"] ?: [UIImage imageNamed:@"orchard.png"];
    UIView *iconGlowWrap = [UIView new];
    iconGlowWrap.layer.shadowColor = rgb(0x10B981).CGColor;
    iconGlowWrap.layer.shadowOpacity = 0.42;
    iconGlowWrap.layer.shadowRadius = 7.0;
    iconGlowWrap.layer.shadowOffset = CGSizeZero;
    iconGlowWrap.translatesAutoresizingMaskIntoConstraints = NO;
    [iconGlowWrap.widthAnchor constraintEqualToConstant:34].active = YES;
    [iconGlowWrap.heightAnchor constraintEqualToConstant:34].active = YES;

    UIImageView *iconView = [[UIImageView alloc] initWithImage:appIconImg];
    iconView.contentMode = UIViewContentModeScaleAspectFill;
    iconView.layer.cornerRadius = 9.0;
    iconView.layer.cornerCurve = kCACornerCurveContinuous;
    iconView.clipsToBounds = YES;
    iconView.layer.borderWidth = 0.6;
    iconView.layer.borderColor = [UIColor colorWithWhite:1.0 alpha:0.28].CGColor;
    [iconGlowWrap addSubview:iconView];
    pinAll(iconView, iconGlowWrap, 0);

    UIStackView *brandText = mkVStack(1);
    UILabel *appTitle = mkLabel(@"Mod Garden", 15, UIFontWeightSemibold, kInkPrimary);
    appTitle.numberOfLines = 1;
    _statusLabel = mkLabel(@"Stardew 1.6.15", 11.5, UIFontWeightRegular, kInkSecondary);
    _statusLabel.numberOfLines = 1;
    [brandText addArrangedSubview:appTitle];
    [brandText addArrangedSubview:_statusLabel];
    [brandRow addArrangedSubview:iconGlowWrap];
    [brandRow addArrangedSubview:brandText];
    UIView *brandWrap = [UIView new];
    [brandWrap addSubview:brandRow];
    pinInsets(brandRow, brandWrap, UIEdgeInsetsMake(2, 4, 4, 2));
    [sideStack addArrangedSubview:brandWrap];

    // 9 Streamlined Grouped Sidebar Rows with Animated Colored Icon Badges (PLAY & MODS | EXPERIENCE | SYSTEM)
    UIScrollView *tabScroll = [UIScrollView new];
    tabScroll.showsVerticalScrollIndicator = NO;
    tabScroll.alwaysBounceVertical = NO;
    tabScroll.translatesAutoresizingMaskIntoConstraints = NO;
    [tabScroll setContentHuggingPriority:UILayoutPriorityDefaultLow forAxis:UILayoutConstraintAxisVertical];
    [tabScroll setContentCompressionResistancePriority:UILayoutPriorityDefaultLow forAxis:UILayoutConstraintAxisVertical];

    _sidebarTabs = mkVStack(2.0);
    _sidebarTabs.translatesAutoresizingMaskIntoConstraints = NO;
    [tabScroll addSubview:_sidebarTabs];
    [NSLayoutConstraint activateConstraints:@[
        [_sidebarTabs.leadingAnchor constraintEqualToAnchor:tabScroll.contentLayoutGuide.leadingAnchor],
        [_sidebarTabs.trailingAnchor constraintEqualToAnchor:tabScroll.contentLayoutGuide.trailingAnchor],
        [_sidebarTabs.topAnchor constraintEqualToAnchor:tabScroll.contentLayoutGuide.topAnchor],
        [_sidebarTabs.bottomAnchor constraintEqualToAnchor:tabScroll.contentLayoutGuide.bottomAnchor],
        [_sidebarTabs.widthAnchor constraintEqualToAnchor:tabScroll.frameLayoutGuide.widthAnchor]
    ]];

    NSArray<NSArray<NSNumber *> *> *tabGroups = @[
        @[@0, @1, @2],    // PLAY & MODS: Setup/Mods, Library, Saves
        @[@3, @4],        // EXPERIENCE: Controls & Engine, Co-op LAN
        @[@8, @6, @9, @7] // SYSTEM: Console, Bug Report, Donate, About
    ];
    NSArray<NSString *> *initIcons = @[
        @"square.and.arrow.down.fill", @"square.stack.3d.up.fill", @"externaldrive.fill",
        @"slider.horizontal.3", @"wifi", @"book.fill",
        @"ladybug.fill", @"sparkles", @"terminal.fill", @"cup.and.saucer.fill"
    ];
    NSArray<UIColor *> *initTints = @[
        kTintBlue, kTintIndigo, kTintOrange,
        kTintGreen, kTintTeal, kTintPurple,
        kTintRed, kTintPink, kTintTeal, rgb(0xF43F5E)
    ];
    _sidebarBadges = [NSMutableDictionary dictionary];
    _sidebarTitles = [NSMutableDictionary dictionary];

    NSMutableArray<SDVAppleButton *> *tBtns = [NSMutableArray array];
    NSMutableArray<UILabel *> *grpLbls = [NSMutableArray array];
    for (NSUInteger g = 0; g < tabGroups.count; g++) {
        UILabel *gl = mkLabel(@"", 10.0, UIFontWeightBold, kInkTertiary);
        gl.numberOfLines = 1;
        UIView *gWrap = [UIView new];
        [gWrap addSubview:gl];
        pinInsets(gl, gWrap, UIEdgeInsetsMake(g == 0 ? 0 : 6, 10, 2, 6));
        [_sidebarTabs addArrangedSubview:gWrap];
        [grpLbls addObject:gl];

        for (NSNumber *num in tabGroups[g]) {
            NSInteger tid = num.integerValue;
            SDVAppleButton *b = [SDVAppleButton buttonWithType:UIButtonTypeCustom];
            b.tag = tid;
            b.layer.cornerRadius = 9.5;
            [b.heightAnchor constraintEqualToConstant:31.5].active = YES;
            [b addTarget:self action:@selector(selectTab:) forControlEvents:UIControlEventTouchUpInside];

            UIStackView *row = mkHStack(8.0);
            row.userInteractionEnabled = NO;
            NSString *sym = (tid >= 0 && tid < (NSInteger)initIcons.count) ? initIcons[tid] : @"circle.fill";
            UIColor *tint = (tid >= 0 && tid < (NSInteger)initTints.count) ? initTints[tid] : kTintBlue;
            SDVAnimatedIconBadge *badge = mkAnimatedIconBadge(sym, tint, 21.0, sdvInferIconAnimStyle(sym));
            UILabel *lbl = mkLabel(@"", 13.0, UIFontWeightRegular, kInkPrimary);
            lbl.numberOfLines = 1;
            lbl.lineBreakMode = NSLineBreakByTruncatingTail;
            [row addArrangedSubview:badge];
            [row addArrangedSubview:lbl];
            [b addSubview:row];
            pinInsets(row, b, UIEdgeInsetsMake(0, 7, 0, 8));

            _sidebarBadges[@(tid)] = badge;
            _sidebarTitles[@(tid)] = lbl;

            [_sidebarTabs addArrangedSubview:b];
            [tBtns addObject:b];
        }
    }
    _tabButtons = tBtns;
    _sidebarGroupLabels = grpLbls;
    [sideStack addArrangedSubview:tabScroll];

    _sidebarHintLbl = mkLabel(@"", 10.5, UIFontWeightRegular, kInkTertiary);
    _sidebarHintLbl.textAlignment = NSTextAlignmentCenter;
    [sideStack addArrangedSubview:_sidebarHintLbl];

#ifdef GARDEN_IN_GAME
    _closeBtn = mkIOSButton(@"Return to Game", @"play.fill", kTintBlue, UIColor.whiteColor, 14, UIEdgeInsetsMake(8, 12, 8, 12));
    [_closeBtn.heightAnchor constraintEqualToConstant:38].active = YES;
    [_closeBtn addTarget:self action:@selector(closeManager) forControlEvents:UIControlEventTouchUpInside];
    [sideStack addArrangedSubview:_closeBtn];
#endif
}

-(void)updateSidebarChrome {
    NSInteger enabledCount = 0;
    for (NSDictionary *m in _catalog) if ([m[@"enabled"] boolValue]) enabledCount++;
    const char *jitBld = getenv("GARDEN_JIT_BUILD");
    const char *jitAct = getenv("GARDEN_JIT_ACTIVE");
    BOOL isJitBuild = (jitBld && jitBld[0] == '1');
    BOOL isJitOn = (jitAct && jitAct[0] == '1');
    if (isJitBuild) {
        _statusLabel.text = _library
            ? [NSString stringWithFormat:(isJitOn ? SDVL(@"%ld active · ⚡ ARM64 JIT", @"%ld mod · ⚡ ARM64 JIT") : SDVL(@"%ld active · JIT Off", @"%ld mod · Chưa bật JIT")), (long)enabledCount]
            : (isJitOn ? @"Stardew 1.6.15 · ⚡ ARM64 JIT" : @"Stardew 1.6.15 · JIT Off");
        _statusLabel.textColor = isJitOn ? kTintGreen : kTintOrange;
    } else {
        _statusLabel.text = _library
            ? [NSString stringWithFormat:SDVL(@"%ld active · 0%% JIT", @"%ld mod · 0%% JIT"), (long)enabledCount]
            : @"Stardew 1.6.15 · 0% JIT";
    }

    if (_sidebarGroupLabels.count >= 3) {
        _sidebarGroupLabels[0].text = SDVL(@"PLAY & MODS", @"CHƠI & MOD");
        _sidebarGroupLabels[1].text = SDVL(@"EXPERIENCE", @"TRẢI NGHIỆM");
        _sidebarGroupLabels[2].text = SDVL(@"SYSTEM", @"HỆ THỐNG");
    }
    if (_sidebarHintLbl) {
        _sidebarHintLbl.text = SDVL(@"Tap 3 fingers × 2 to toggle", @"Chạm 3 ngón × 2 để mở");
    }
    if (_closeBtn) {
        [_closeBtn setTitle:SDVL(@"Return to Game", @"Về game") forState:UIControlStateNormal];
    }
    if (_langPillBtn) {
        [_langPillBtn setTitle:(sdvIsVietnamese() ? @"VI" : @"EN") forState:UIControlStateNormal];
    }

    BOOL ready = _root.path.length && [gameDataStatus(_root.path)[@"ready"] boolValue];
    NSString *tab0Short = !ready ? SDVL(@"Setup", @"Thiết lập")
        : (_stagedFiles.count > 0 ? [NSString stringWithFormat:SDVL(@"Install (%lu)", @"Cài Mod (%lu)"), (unsigned long)_stagedFiles.count] : SDVL(@"Install", @"Cài Mod"));
    NSArray *titles = @[
        tab0Short,
        _catalog.count > 0 ? [NSString stringWithFormat:SDVL(@"Library (%lu)", @"Thư viện (%lu)"), (unsigned long)_catalog.count] : SDVL(@"Library", @"Thư viện"),
        _savesList.count > 0 ? [NSString stringWithFormat:SDVL(@"Saves (%lu)", @"File Save (%lu)"), (unsigned long)_savesList.count] : SDVL(@"Saves", @"File Save"),
        SDVL(@"Controls & Engine", @"Điều khiển & Máy"),
        SDVL(@"Co-op LAN", @"Co-op LAN"),
        SDVL(@"Guide", @"Hướng dẫn"),
        SDVL(@"Bug Report", @"Báo lỗi"),
        SDVL(@"About", @"Thông tin"),
        SDVL(@"Console", @"Console Log"),
        SDVL(@"Donate", @"Ủng hộ")
    ];
    NSArray *navTitles = @[
        ready ? SDVL(@"Install Mods", @"Cài đặt Mod") : SDVL(@"Setup Launcher", @"Thiết lập Launcher"),
        SDVL(@"Mod Library", @"Thư viện Mod"),
        SDVL(@"Save Manager", @"Quản lý File Save"),
        SDVL(@"Controls & Engine", @"Điều khiển & Hiệu năng"),
        SDVL(@"Co-op LAN / IP", @"Co-op LAN / IP"),
        SDVL(@"Guide", @"Hướng dẫn"),
        SDVL(@"Bug Report", @"Báo lỗi Online"),
        SDVL(@"About & Community", @"Thông tin & Cộng đồng"),
        SDVL(@"Realtime Console", @"Console Log"),
        SDVL(@"Support & Donate", @"Ủng hộ Garden Launcher")
    ];

    if (_tab >= 0 && _tab < (NSInteger)navTitles.count) {
        NSString *newNavTitle = navTitles[_tab];
        if (![_navTitleLabel.text isEqualToString:newNavTitle] && !UIAccessibilityIsReduceMotionEnabled()) {
            CATransition *tr = [CATransition animation];
            tr.type = kCATransitionFade;
            tr.duration = 0.16;
            [_navTitleLabel.layer addAnimation:tr forKey:@"sdvNavFade"];
        }
        _navTitleLabel.text = newNavTitle;
    }
    NSDictionary *updBadge = sdvAvailableLauncherUpdate(NO);
    if (_verPillLabel) {
        if (updBadge) {
            if ([updBadge[@"canHotPatch"] boolValue]) {
                _verPillLabel.text = [NSString stringWithFormat:SDVL(@"  ⚡ Update v%@  ", @"  ⚡ Cập nhật v%@  "), updBadge[@"version"]];
            } else {
                _verPillLabel.text = [NSString stringWithFormat:SDVL(@"  🔔 v%@ Ready  ", @"  🔔 Có bản v%@  "), updBadge[@"version"]];
            }
            _verPillLabel.backgroundColor = [kTintGreen colorWithAlphaComponent:0.16];
            _verPillLabel.textColor = kTintGreen;
        } else if (sdvActiveHotPatchInfo() != nil) {
            _verPillLabel.text = [NSString stringWithFormat:@"  ⚡ v%@  ", sdvEffectiveAppVersion()];
            _verPillLabel.backgroundColor = [kTintTeal colorWithAlphaComponent:0.14];
            _verPillLabel.textColor = kTintTeal;
        } else {
            _verPillLabel.text = @"  v" kSDVAppVersion @"  ";
            _verPillLabel.backgroundColor = [kTintBlue colorWithAlphaComponent:0.12];
            _verPillLabel.textColor = kTintBlue;
        }
    }

    for (NSInteger i = 0; i < (NSInteger)_tabButtons.count; i++) {
        SDVAppleButton *b = _tabButtons[i];
        NSInteger tid = b.tag;
        if (tid < 0 || tid >= (NSInteger)titles.count) continue;
        BOOL active = (tid == _tab);
        UIColor *activeBg = (tid == 9) ? rgba(0xE11D48, 0.90) : rgba(0x4F46E5, 0.90);
        b.backgroundColor = active ? activeBg : UIColor.clearColor;
        b.layer.borderWidth = active ? 0.8 : 0.0;
        b.layer.borderColor = active ? [UIColor colorWithWhite:1.0 alpha:0.32].CGColor : UIColor.clearColor.CGColor;
        UILabel *lbl = _sidebarTitles[@(tid)];
        if (lbl) {
            lbl.text = titles[tid];
            lbl.textColor = active ? UIColor.whiteColor : kInkPrimary;
            lbl.font = iosFont(13.0, active ? UIFontWeightSemibold : UIFontWeightRegular);
        }
    }
}

-(void)selectTab:(UIButton *)sender {
    if (_tab == sender.tag) return;
    if (_tab == 6) [self.view endEditing:YES];
    _tab = sender.tag;
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    SDVAnimatedIconBadge *bBadge = _sidebarBadges[@(_tab)];
    if (bBadge) [bBadge playTapBounce];
    if (_tab == 2) {
        _savesList = sdvListSaves(_root.path);
    } else if (_tab == 3) {
        if (_root.path.length) sdvMarkHotPatchBootSucceeded(_root.path);
        _uiCfg = [SDVUiConfig loadFromDocuments:_root.path];
        _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
    }
    [self renderAll:YES];
    [_scroll setContentOffset:CGPointZero animated:NO];
}

-(void)renderAll:(BOOL)animate {
    [self updateSidebarChrome];
    for (UIView *v in _pane.arrangedSubviews) {
        [_pane removeArrangedSubview:v];
        [v removeFromSuperview];
    }
    _preview = nil;
    _hudPreview = nil;
    _hudPreviewMetaLbl = nil;
    _presetButtons = nil;
    _creditCard = nil;
    _ramHeadlineLbl = nil;
    _ramDetailLbl = nil;
    _ramBarTrack = nil;
    _ramBarFill = nil;
    _ramBarFillW = nil;
    [_ramUiTimer invalidate];
    _ramUiTimer = nil;
    [_consoleTimer invalidate];
    _consoleTimer = nil;
    _consoleTextView = nil;
    _consoleMetaLbl = nil;
    _consoleLiveBtn = nil;
    _consoleScrollBtn = nil;
    _consoleLiveDot = nil;
    [_sliderLabels removeAllObjects];

    if (_message.length) {
        UIStackView *row = mkHStack(10);
        UIColor *tint = _messageIsError ? kTintRed : kTintGreen;
        UIImageView *ic = [[UIImageView alloc] initWithImage:sfIcon(_messageIsError ? @"exclamationmark.triangle.fill" : @"checkmark.circle.fill", 18, UIImageSymbolWeightSemibold)];
        ic.tintColor = tint;
        [ic setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
        UILabel *ml = mkLabel(_message, 13, UIFontWeightMedium, kInkPrimary);
        SDVAppleButton *x = mkIOSButton(@"", @"xmark", kBgCardSubtle, kInkSecondary, 11.5, UIEdgeInsetsMake(5, 6, 5, 6));
        x.layer.cornerRadius = 11;
        [x setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
        [x addTarget:self action:@selector(clearMessage) forControlEvents:UIControlEventTouchUpInside];
        [row addArrangedSubview:ic];
        [row addArrangedSubview:ml];
        [row addArrangedSubview:x];
        UIView *banner = mkGroupedCard(row, UIEdgeInsetsMake(10, 12, 10, 10));
        banner.backgroundColor = [tint colorWithAlphaComponent:0.12];
        [_pane addArrangedSubview:banner];
    }

    // Show Launcher Update Card (with concise summary of what the update fixes!) at top of Mod Garden / Launcher Setup
    NSDictionary *updInfo = sdvAvailableLauncherUpdate(_tab == 7);
    if (updInfo && _tab != 6) {
        [_pane addArrangedSubview:[self buildLauncherUpdateCard:updInfo]];
    }

    if (_tab == 6) {
        _scroll.hidden = YES;
        _bugTabVC.docsPath = _root.path ?: [fm() URLsForDirectory:NSDocumentDirectory inDomains:NSUserDomainMask].firstObject.path;
        _bugTabVC.view.hidden = NO;
        [_bugTabVC refreshBundleIfNeeded];
        if (animate && !UIAccessibilityIsReduceMotionEnabled()) {
            _bugTabVC.view.alpha = 0.35;
            [UIView animateWithDuration:0.18 delay:0 options:UIViewAnimationOptionCurveEaseOut animations:^{
                self->_bugTabVC.view.alpha = 1.0;
            } completion:nil];
        }
        return;
    }

    _bugTabVC.view.hidden = YES;
    _scroll.hidden = NO;

    if (_tab == 0) [self renderInstallTab];
    else if (_tab == 1) [self renderLibraryTab];
    else if (_tab == 2) [self renderSavesTab];
    else if (_tab == 3) [self renderUiStudioTab];
    else if (_tab == 4) [self renderCoopTab];
    else if (_tab == 8) [self renderConsoleLogTab];
    else if (_tab == 9) [self renderDonateTab];
    else [self renderCreditTab];

    if (animate && !UIAccessibilityIsReduceMotionEnabled()) {
        sdvAnimateStaggeredCards(_pane);
    }
}

-(void)clearMessage { _message = nil; [self renderAll:NO]; }

// ============================================================
// TAB 0: SETUP & MOD INSTALLER (Clean EN/VI · Zero Clutter)
// ============================================================
-(UIView *)mkChecklistRow:(NSString *)title sub:(NSString *)sub ok:(BOOL)ok {
    UIStackView *row = mkHStack(10);
    UIImageView *ic = [[UIImageView alloc] initWithImage:sfIcon(ok ? @"checkmark.circle.fill" : @"exclamationmark.circle.fill", 20, UIImageSymbolWeightMedium)];
    ic.tintColor = ok ? kTintGreen : kTintRed;
    [ic setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
    UIStackView *txt = mkVStack(1);
    [txt addArrangedSubview:mkLabel(title, 13.5, UIFontWeightSemibold, kInkPrimary)];
    if (sub.length) [txt addArrangedSubview:mkLabel(sub, 12, UIFontWeightRegular, kInkSecondary)];
    [row addArrangedSubview:ic];
    [row addArrangedSubview:txt];
    [row addArrangedSubview:[UIView new]];
    [row addArrangedSubview:mkBadgePill(ok ? SDVL(@"Ready", @"Đã có") : SDVL(@"Missing", @"Thiếu"), [ok ? kTintGreen : kTintRed colorWithAlphaComponent:0.14], ok ? kTintGreen : kTintRed, 11)];
    return row;
}

-(void)renderInstallTab {
#ifdef GARDEN_IN_GAME
    NSDictionary *gstat = gameDataStatus(_root.path);
    if (![gstat[@"ready"] boolValue]) {
        NSString *appNm = sdvAppDisplayName();
        UIStackView *hero = mkVStack(12);
        UIStackView *top = mkHStack(12);
        [top addArrangedSubview:mkAnimatedIconBadge(@"arrow.down.doc.fill", kTintBlue, 42, SDVIconAnimBreathe)];
        UIStackView *ht = mkVStack(2);
        UIStackView *htTitleRow = mkHStack(4);
        [htTitleRow addArrangedSubview:mkLabel([NSString stringWithFormat:SDVL(@"Set up %@", @"Thiết lập %@"), appNm], 17, UIFontWeightSemibold, kInkPrimary)];
        [htTitleRow addArrangedSubview:mkFeatureInfoButton(
            SDVL(@"Import Stardew Valley PC 1.6.15", @"Hướng dẫn nạp game PC 1.6.15"),
            [NSString stringWithFormat:SDVL(
                @"Method 1 (Recommended): Zip your Stardew Valley PC 1.6.15 folder (.ZIP/.RAR/.7Z) and tap Import Game Archive.\n\nMethod 2 (Manual): Copy Content/ and all 4 core DLLs (Stardew Valley.dll, StardewValley.GameData.dll, xTile.dll, BmFont.dll) into Files → On My iPhone → %@ → StardewValley.\n\nSMAPI 4.5.2 and runtime helpers are built-in. Reopen the app once all items are Ready.",
                @"Cách 1 (Khuyên dùng): Nén thư mục Stardew Valley PC 1.6.15 (.ZIP/.RAR/.7Z) rồi bấm Nhập gói game.\n\nCách 2 (Thủ công): Chép Content/ và đủ 4 tệp Stardew Valley.dll, StardewValley.GameData.dll, xTile.dll, BmFont.dll vào Tệp → Trên iPhone → %@ → StardewValley.\n\nSMAPI 4.5.2 & thư viện phụ đã tích hợp sẵn. Sau khi đủ, mở lại app để vào game."), appNm],
            @"arrow.down.doc.fill", kTintBlue)];
        [htTitleRow addArrangedSubview:[UIView new]];
        [ht addArrangedSubview:htTitleRow];
        [ht addArrangedSubview:mkLabel(SDVL(@"Clean 0% JIT launcher with SMAPI 4.5.2 built in. Import your PC 1.6.15 game files to play.", @"Launcher sạch 0% JIT tích hợp sẵn SMAPI 4.5.2. Nạp dữ liệu Stardew Valley PC 1.6.15 để bắt đầu."), 12.5, UIFontWeightRegular, kInkSecondary)];
        [top addArrangedSubview:ht];
        [hero addArrangedSubview:top];

        UIStackView *btns = mkHStack(8);
        SDVAppleButton *impBtn = mkIOSButton(SDVL(@"Import Game Archive (.ZIP)", @"Nhập gói dữ liệu game (.ZIP)"), @"square.and.arrow.down.fill", kTintBlue, UIColor.whiteColor, 14, UIEdgeInsetsMake(11, 14, 11, 14));
        [impBtn addTarget:self action:@selector(importGameDataTapped) forControlEvents:UIControlEventTouchUpInside];
        SDVAppleButton *chkBtn = mkIOSButton(SDVL(@"Recheck", @"Kiểm tra lại"), @"arrow.clockwise", kBgCardSubtle, kInkPrimary, 13.5, UIEdgeInsetsMake(11, 13, 11, 13));
        [chkBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
        [chkBtn addTarget:self action:@selector(recheckGameData) forControlEvents:UIControlEventTouchUpInside];
        [btns addArrangedSubview:impBtn];
        [btns addArrangedSubview:chkBtn];
        [hero addArrangedSubview:btns];
        [_pane addArrangedSubview:mkGroupedCard(hero, UIEdgeInsetsMake(14, 14, 14, 14))];
        [_pane addArrangedSubview:[self makeDiscordHeroCardWithSubtitle:nil]];

        NSArray<NSString *> *missComp = gstat[@"missingCompanionDlls"] ?: @[];
        BOOL hasComp = [gstat[@"hasCompanionDlls"] boolValue];
        NSString *compSub = hasComp
            ? @"StardewValley.GameData.dll · xTile.dll · BmFont.dll"
            : [NSString stringWithFormat:SDVL(@"Missing: %@", @"Còn thiếu: %@"), [missComp componentsJoinedByString:@", "]];
        [_pane addArrangedSubview:mkSectionTitle([NSString stringWithFormat:SDVL(@"Required Files · Files → %@ → StardewValley", @"Trạng thái tệp · Tệp → %@ → StardewValley"), appNm])];
        [_pane addArrangedSubview:mkGroupedRows(@[
            [self mkChecklistRow:@"Stardew Valley.dll" sub:SDVL(@"PC 1.6.15 main assembly", @"Tệp chạy chính bản PC 1.6.15") ok:[gstat[@"hasSdvDll"] boolValue]],
            [self mkChecklistRow:SDVL(@"3 Core PC Libraries (.dll)", @"3 thư viện lõi PC (.dll)") sub:compSub ok:hasComp],
            [self mkChecklistRow:SDVL(@"Content/ Folder", @"Thư mục Content/") sub:SDVL(@"Game sprites, maps & audio", @"Tài nguyên hình ảnh, bản đồ, âm thanh") ok:[gstat[@"hasContent"] boolValue]],
            [self mkChecklistRow:@"SMAPI 4.5.2" sub:SDVL(@"Built-in open-source mod loader", @"Đã tích hợp sẵn trong Launcher") ok:([gstat[@"hasSmapi"] boolValue] && [gstat[@"hasSmapiInternal"] boolValue])]
        ], 44)];
        return;
    }
    if (!_library) {
        UIStackView *box = mkVStack(10);
        [box addArrangedSubview:mkLabel(SDVL(@"Game Data Ready", @"Dữ liệu game đã sẵn sàng"), 16, UIFontWeightSemibold, kInkPrimary)];
        [box addArrangedSubview:mkLabel(SDVL(@"All core PC 1.6.15 files and Content/ detected.", @"Đã phát hiện đủ 4 tệp .dll lõi PC và Content/."), 13, UIFontWeightRegular, kInkSecondary)];
        SDVAppleButton *btn = mkIOSButton(SDVL(@"Load Mod Library", @"Đọc danh sách Mod"), @"arrow.clockwise", kTintBlue, UIColor.whiteColor, 14, UIEdgeInsetsMake(10, 14, 10, 14));
        [btn addTarget:self action:@selector(refresh) forControlEvents:UIControlEventTouchUpInside];
        [box addArrangedSubview:btn];
        [_pane addArrangedSubview:mkGroupedCard(box, UIEdgeInsetsMake(14, 14, 14, 14))];
        return;
    }
#else
    if (!_library) {
        UIStackView *box = mkVStack(10);
        [box addArrangedSubview:mkLabel(SDVL(@"Connect Stardew Folder", @"Kết nối thư mục game"), 16, UIFontWeightSemibold, kInkPrimary)];
        SDVAppleButton *btn = mkIOSButton(SDVL(@"Choose Folder", @"Chọn thư mục game"), @"folder.fill", kTintBlue, UIColor.whiteColor, 14, UIEdgeInsetsMake(10, 14, 10, 14));
        [btn addTarget:self action:@selector(folder) forControlEvents:UIControlEventTouchUpInside];
        [box addArrangedSubview:btn];
        [_pane addArrangedSubview:mkGroupedCard(box, UIEdgeInsetsMake(14, 14, 14, 14))];
        return;
    }
#endif

    // Active Batch Preview
    if (_plan) {
        [_pane addArrangedSubview:mkSectionTitle(SDVL(@"Install Queue", @"Hàng chờ cài đặt"))];
        UIStackView *ps = mkVStack(10);
        UIStackView *hdr = mkHStack(8);
        [hdr addArrangedSubview:mkBadgePill([NSString stringWithFormat:SDVL(@"%lu PKG", @"%lu GÓI"), (unsigned long)_stagedFiles.count], [kTintBlue colorWithAlphaComponent:0.14], kTintBlue, 11)];
        [hdr addArrangedSubview:mkLabel(SDVL(@"Ready to Install", @"Sẵn sàng cài vào game"), 15, UIFontWeightSemibold, kInkPrimary)];
        [hdr addArrangedSubview:[UIView new]];
        [hdr addArrangedSubview:mkBadgePill([NSString stringWithFormat:SDVL(@"%lu files", @"%lu tệp"), (unsigned long)[_plan[@"map"] count]], [kTintGreen colorWithAlphaComponent:0.14], kTintGreen, 11)];
        [ps addArrangedSubview:hdr];

        if (_stagedFiles.count) {
            UIStackView *fBox = mkVStack(4);
            [fBox addArrangedSubview:mkLabel(SDVL(@"Selected Archives", @"Tệp nguồn đã chọn"), 12, UIFontWeightSemibold, kInkSecondary)];
            for (NSString *fn in _stagedFiles) {
                UILabel *fl = mkLabel([@"• " stringByAppendingString:fn], 13, UIFontWeightRegular, kInkPrimary);
                fl.numberOfLines = 1;
                fl.lineBreakMode = NSLineBreakByTruncatingMiddle;
                [fBox addArrangedSubview:fl];
            }
            UIView *fWrap = [UIView new];
            fWrap.backgroundColor = kBgCardSubtle;
            fWrap.layer.cornerRadius = 10;
            fWrap.layer.cornerCurve = kCACornerCurveContinuous;
            [fWrap addSubview:fBox];
            pinInsets(fBox, fWrap, UIEdgeInsetsMake(8, 10, 8, 10));
            [ps addArrangedSubview:fWrap];
        }

        NSArray *names = _plan[@"names"];
        if (names.count) {
            UIStackView *modList = mkVStack(3);
            [modList addArrangedSubview:mkLabel(SDVL(@"Items to Install", @"Nội dung sẽ cài"), 12, UIFontWeightSemibold, kInkSecondary)];
            for (NSString *n in names) {
                [modList addArrangedSubview:mkLabel([@"✓ " stringByAppendingString:n], 13.5, UIFontWeightSemibold, kTintGreen)];
            }
            [ps addArrangedSubview:modList];
        }

        NSArray<NSString *> *mobileWarns = _plan[@"mobileWarnings"];
        if (mobileWarns.count) {
            UIStackView *mBoxStack = mkVStack(6);
            UIStackView *mHdr = mkHStack(7);
            UIImageView *mIc = [[UIImageView alloc] initWithImage:sfIcon(@"exclamationmark.triangle.fill", 16, UIImageSymbolWeightBold)];
            mIc.tintColor = kTintOrange;
            [mIc setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
            UILabel *mTitle = mkLabel(SDVL(@"Warning: Android/Mobile-Only Mod", @"Cảnh báo: Mod dành cho bản Mobile/Android"), 13.5, UIFontWeightBold, kTintOrange);
            [mHdr addArrangedSubview:mIc];
            [mHdr addArrangedSubview:mTitle];
            [mBoxStack addArrangedSubview:mHdr];

            [mBoxStack addArrangedSubview:mkLabel(SDVL(@"Garden Launcher runs Stardew Valley PC 1.6.15. Prefer PC 1.6 versions of mods when available.", @"Garden Launcher chạy lõi PC 1.6.15. Nên ưu tiên bản PC 1.6 nếu có."), 12.5, UIFontWeightRegular, kInkPrimary)];
            for (NSString *mw in mobileWarns) {
                [mBoxStack addArrangedSubview:mkLabel([@"• " stringByAppendingString:mw], 12, UIFontWeightMedium, kInkSecondary)];
            }
            UIView *mWrap = [UIView new];
            mWrap.backgroundColor = [kTintOrange colorWithAlphaComponent:0.13];
            mWrap.layer.cornerRadius = 11;
            mWrap.layer.cornerCurve = kCACornerCurveContinuous;
            mWrap.layer.borderWidth = 1.0;
            mWrap.layer.borderColor = [kTintOrange colorWithAlphaComponent:0.45].CGColor;
            [mWrap addSubview:mBoxStack];
            pinInsets(mBoxStack, mWrap, UIEdgeInsetsMake(10, 12, 10, 12));
            [ps addArrangedSubview:mWrap];
        }

        for (NSString *w in _plan[@"warnings"]) {
            UILabel *wl = mkLabel(w, 12.5, UIFontWeightMedium, kTintRed);
            UIView *wBox = [UIView new];
            wBox.backgroundColor = [kTintRed colorWithAlphaComponent:0.11];
            wBox.layer.cornerRadius = 9;
            [wBox addSubview:wl];
            pinInsets(wl, wBox, UIEdgeInsetsMake(7, 10, 7, 10));
            [ps addArrangedSubview:wBox];
        }

        UIStackView *acts = mkHStack(8);
        SDVAppleButton *bApply = mkIOSButton([NSString stringWithFormat:SDVL(@"Install All (%lu)", @"Cài tất cả (%lu)"), (unsigned long)_stagedFiles.count], @"arrow.down.circle.fill", kTintBlue, UIColor.whiteColor, 13.5, UIEdgeInsetsMake(10, 12, 10, 12));
        sdvAttachShimmer(bApply, 2.6);
        [bApply addTarget:self action:@selector(apply) forControlEvents:UIControlEventTouchUpInside];
        SDVAppleButton *bAdd = mkIOSButton(SDVL(@"Add", @"Thêm"), @"plus", kBgCardSubtle, kTintBlue, 13, UIEdgeInsetsMake(10, 10, 10, 10));
        [bAdd addTarget:self action:@selector(addMorePackages) forControlEvents:UIControlEventTouchUpInside];
        SDVAppleButton *bPaths = mkIOSButton(SDVL(@"Files", @"Xem tệp"), @"list.bullet", kBgCardSubtle, kInkPrimary, 13, UIEdgeInsetsMake(10, 10, 10, 10));
        [bPaths addTarget:self action:@selector(paths) forControlEvents:UIControlEventTouchUpInside];
        SDVAppleButton *bCancel = mkIOSButton(SDVL(@"Cancel", @"Hủy"), @"xmark", [kTintRed colorWithAlphaComponent:0.13], kTintRed, 13, UIEdgeInsetsMake(10, 10, 10, 10));
        [bCancel addTarget:self action:@selector(cancelPlan) forControlEvents:UIControlEventTouchUpInside];
        [acts addArrangedSubview:bApply];
        [acts addArrangedSubview:bAdd];
        [acts addArrangedSubview:bPaths];
        [acts addArrangedSubview:bCancel];
        [ps addArrangedSubview:acts];

        [_pane addArrangedSubview:mkGroupedCard(ps, UIEdgeInsetsMake(14, 14, 14, 14))];
        return;
    }

    // Hero Multi-File Mod Picker Card
    UIStackView *hero = mkVStack(12);
    UIStackView *heroTop = mkHStack(12);
    [heroTop addArrangedSubview:mkAnimatedIconBadge(@"shippingbox.fill", kTintBlue, 38, SDVIconAnimBreathe)];
    UIStackView *heroTxt = mkVStack(1.5);
    UIStackView *heroTitleRow = mkHStack(4);
    [heroTitleRow addArrangedSubview:mkLabel(SDVL(@"Install Mods & Content Packs", @"Cài đặt Mod & Gói nội dung"), 15.5, UIFontWeightSemibold, kInkPrimary)];
    [heroTitleRow addArrangedSubview:mkFeatureInfoButton(
        SDVL(@"Multi-Format Mod Installer", @"Bộ cài Mod đa định dạng"),
        SDVL(@"Supports .ZIP, .RAR, .7Z, .TAR.GZ, .TAR.XZ, .XNB, or unzipped mod folders. Select multiple files at once — automatically merges i18n translations, unwraps nested archives, and backs up before overwriting.",
             @"Hỗ trợ .ZIP, .RAR, .7Z, .TAR.GZ, .TAR.XZ, .XNB hoặc thư mục mod đã giải nén. Chọn nhiều gói cùng lúc — tự gộp bản dịch i18n, bung gói lồng nhau và tự sao lưu trước khi cài."),
        @"shippingbox.fill", kTintBlue)];
    [heroTitleRow addArrangedSubview:[UIView new]];
    [heroTxt addArrangedSubview:heroTitleRow];
    [heroTxt addArrangedSubview:mkLabel(SDVL(@"ZIP · RAR · 7Z · XNB · Folder", @"ZIP · RAR · 7Z · XNB · Thư mục"), 12, UIFontWeightRegular, kInkSecondary)];
    [heroTop addArrangedSubview:heroTxt];
    [hero addArrangedSubview:heroTop];

    UIStackView *pickRow = mkHStack(8);
    SDVAppleButton *pickBtn = mkIOSButton(SDVL(@"Select Mod Archives", @"Chọn tệp Mod"), @"plus.circle.fill", kTintBlue, UIColor.whiteColor, 13.5, UIEdgeInsetsMake(11, 12, 11, 12));
    sdvAttachShimmer(pickBtn, 3.4);
    [pickBtn addTarget:self action:@selector(package) forControlEvents:UIControlEventTouchUpInside];
    SDVAppleButton *pickDirBtn = mkIOSButton(SDVL(@"Mod Folder", @"Thư mục Mod"), @"folder.badge.plus", [kTintGreen colorWithAlphaComponent:0.15], kTintGreen, 13.5, UIEdgeInsetsMake(11, 12, 11, 12));
    [pickDirBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
    [pickDirBtn addTarget:self action:@selector(pickModFolder) forControlEvents:UIControlEventTouchUpInside];
    [pickRow addArrangedSubview:pickBtn];
    [pickRow addArrangedSubview:pickDirBtn];
    [hero addArrangedSubview:pickRow];

    [_pane addArrangedSubview:mkGroupedCard(hero, UIEdgeInsetsMake(14, 14, 14, 14))];
    [_pane addArrangedSubview:[self makeDiscordHeroCardWithSubtitle:nil]];

#ifdef GARDEN_IN_GAME
    {
        [_pane addArrangedSubview:mkSectionTitle(SDVL(@"Game Data & Content (.XNB)", @"Dữ liệu Game & Content (.XNB)"))];
        UIStackView *gdBox = mkVStack(10);
        UIStackView *gdTop = mkHStack(10);
        [gdTop addArrangedSubview:mkAnimatedIconBadge(@"folder.fill.badge.gearshape", kTintIndigo, 34, SDVIconAnimSweep)];
        UIStackView *gdTitleRow = mkHStack(4);
        [gdTitleRow addArrangedSubview:mkLabel(SDVL(@"Re-Import Game / Content", @"Nạp lại Game / Content"), 14.5, UIFontWeightSemibold, kInkPrimary)];
        [gdTitleRow addArrangedSubview:mkFeatureInfoButton(
            SDVL(@"Direct Game & Content Access", @"Truy cập & Nạp lại Content"),
            [NSString stringWithFormat:SDVL(@"StardewValley/Content/ is directly accessible in Files → On My iPhone → %@. You can also re-import a game/Content archive or folder anytime without touching Saves or Mods.",
                                            @"Thư mục StardewValley/Content/ mở trực tiếp trong Tệp → Trên iPhone → %@. Bạn cũng có thể nạp lại gói Content/Game bất kỳ lúc nào mà vẫn giữ nguyên 100%% Save & Mod."), sdvAppDisplayName()],
            @"folder.fill.badge.gearshape", kTintIndigo)];
        [gdTitleRow addArrangedSubview:[UIView new]];
        [gdTop addArrangedSubview:gdTitleRow];
        [gdBox addArrangedSubview:gdTop];

        UIStackView *gdBtns = mkHStack(8);
        SDVAppleButton *reImpBtn = mkIOSButton(SDVL(@"Import Archive", @"Nhập file nén"), @"arrow.triangle.2.circlepath.doc.on.clipboard", [kTintIndigo colorWithAlphaComponent:0.15], kTintIndigo, 13, UIEdgeInsetsMake(9, 12, 9, 12));
        [reImpBtn addTarget:self action:@selector(importGameDataTapped) forControlEvents:UIControlEventTouchUpInside];
        SDVAppleButton *reDirBtn = mkIOSButton(SDVL(@"Select Folder", @"Chọn thư mục"), @"folder", kBgCardSubtle, kInkPrimary, 12.5, UIEdgeInsetsMake(9, 11, 9, 11));
        [reDirBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
        [reDirBtn addTarget:self action:@selector(importGameDataFolderTapped) forControlEvents:UIControlEventTouchUpInside];
        [gdBtns addArrangedSubview:reImpBtn];
        [gdBtns addArrangedSubview:reDirBtn];
        [gdBox addArrangedSubview:gdBtns];
        [_pane addArrangedSubview:mkGroupedCard(gdBox, UIEdgeInsetsMake(12, 14, 12, 14))];
    }
#endif

    // Undo Row
    if (_last.length) {
        [_pane addArrangedSubview:mkSectionTitle(SDVL(@"Last Install", @"Hoàn tác gần nhất"))];
        UIStackView *uRow = mkHStack(10);
        [uRow addArrangedSubview:mkAnimatedIconBadge(@"arrow.uturn.backward", kTintOrange, 28, SDVIconAnimSweep)];
        UIStackView *uText = mkVStack(1);
        [uText addArrangedSubview:mkLabel(SDVL(@"Recent Package", @"Gói vừa cài đặt"), 13.5, UIFontWeightSemibold, kInkPrimary)];
        UILabel *ul = mkLabel(_last, 12, UIFontWeightRegular, kInkSecondary);
        ul.numberOfLines = 1;
        ul.lineBreakMode = NSLineBreakByTruncatingTail;
        [uText addArrangedSubview:ul];
        SDVAppleButton *uBtn = mkIOSButton(SDVL(@"Undo", @"Hoàn tác"), nil, [kTintOrange colorWithAlphaComponent:0.14], kTintOrange, 13, UIEdgeInsetsMake(7, 12, 7, 12));
        [uBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
        [uBtn addTarget:self action:@selector(askUndo) forControlEvents:UIControlEventTouchUpInside];
        [uRow addArrangedSubview:uText];
        [uRow addArrangedSubview:uBtn];
        [_pane addArrangedSubview:mkGroupedCard(uRow, UIEdgeInsetsMake(10, 14, 10, 14))];
    }
}

// ============================================================
// TAB 1: MOD LIBRARY (Apple Inset Grouped List)
// ============================================================
-(void)renderLibraryTab {
    NSInteger onCount = 0;
    for (NSDictionary *m in _catalog) if ([m[@"enabled"] boolValue]) onCount++;

    UIStackView *hdr = mkHStack(6);
    UILabel *secLbl = mkSectionHeader([NSString stringWithFormat:SDVL(@"Installed (%ld/%lu)", @"Đã cài (%ld/%lu)"), (long)onCount, (unsigned long)_catalog.count]);
    [hdr addArrangedSubview:secLbl];
    [hdr addArrangedSubview:mkFeatureInfoButton(
        SDVL(@"Mod Library Tools", @"Công cụ Thư viện Mod"),
        SDVL(@"• Profiles: Save & switch modpacks or toggle Safe Mode without deleting mods.\n• Fix Case: Repairs PC/APFS filename casing mismatches in Mods/ and Content/.\n• Slider icon on any mod: Edit its config.json directly before launching.",
             @"• Hồ sơ: Lưu/chuyển nhanh bộ Mod hoặc bật Safe Mode tắt tạm Mod ngoài không mất file.\n• Sửa Hoa/Thường: Tự sửa lệch chữ hoa/thường APFS cho Mod PC & Content/.\n• Nút thanh trượt trên từng Mod: Chỉnh trực tiếp config.json trước khi vào game."),
        @"square.stack.3d.up.fill", kTintIndigo)];
    [hdr addArrangedSubview:[UIView new]];
    SDVAppleButton *profBtn = mkIOSButton(SDVL(@"Profiles", @"Hồ sơ"), @"square.stack.3d.up.fill", [kTintPurple colorWithAlphaComponent:0.14], kTintPurple, 12, UIEdgeInsetsMake(5, 9, 5, 9));
    [profBtn addTarget:self action:@selector(openModProfilesSheet:) forControlEvents:UIControlEventTouchUpInside];
    [hdr addArrangedSubview:profBtn];
    SDVAppleButton *caseBtn = mkIOSButton(SDVL(@"Fix Case", @"Sửa APFS"), @"textformat.abc", [kTintTeal colorWithAlphaComponent:0.14], kTintTeal, 12, UIEdgeInsetsMake(5, 9, 5, 9));
    [caseBtn addTarget:self action:@selector(healCaseSensitivityTapped) forControlEvents:UIControlEventTouchUpInside];
    [hdr addArrangedSubview:caseBtn];
    SDVAppleButton *ref = mkIOSButton(@"", @"arrow.clockwise", [kTintBlue colorWithAlphaComponent:0.12], kTintBlue, 12, UIEdgeInsetsMake(5, 8, 5, 8));
    [ref addTarget:self action:@selector(refresh) forControlEvents:UIControlEventTouchUpInside];
    [hdr addArrangedSubview:ref];
    UIView *hdrWrap = [UIView new];
    [hdrWrap addSubview:hdr];
    pinInsets(hdr, hdrWrap, UIEdgeInsetsMake(2, 12, 0, 4));
    [_pane addArrangedSubview:hdrWrap];

    if (_catalog.count > 0) {
        UIStackView *fltBox = mkHStack(8);
        UITextField *searchTf = [UITextField new];
        searchTf.placeholder = SDVL(@"Search mods, authors, folders…", @"Tìm tên mod, tác giả, thư mục…");
        searchTf.text = _modSearchQuery ?: @"";
        searchTf.font = [UIFont systemFontOfSize:13 weight:UIFontWeightRegular];
        searchTf.textColor = kInkPrimary;
        searchTf.clearButtonMode = UITextFieldViewModeWhileEditing;
        searchTf.returnKeyType = UIReturnKeySearch;
        searchTf.autocorrectionType = UITextAutocorrectionTypeNo;
        searchTf.autocapitalizationType = UITextAutocapitalizationTypeNone;
        [searchTf addTarget:self action:@selector(modSearchEditingEnded:) forControlEvents:UIControlEventEditingDidEnd | UIControlEventEditingDidEndOnExit];
        [fltBox addArrangedSubview:searchTf];

        UISegmentedControl *fSeg = [[UISegmentedControl alloc] initWithItems:@[SDVL(@"All", @"Tất cả"), SDVL(@"On", @"Bật"), SDVL(@"Off", @"Tắt")]];
        fSeg.selectedSegmentIndex = MAX(0, MIN(2, _modFilterMode));
        [fSeg setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
        [fSeg addTarget:self action:@selector(modFilterSegChanged:) forControlEvents:UIControlEventValueChanged];
        [fltBox addArrangedSubview:fSeg];
        [_pane addArrangedSubview:mkGroupedCard(fltBox, UIEdgeInsetsMake(8, 12, 8, 12))];
    }

    if (!_catalog.count && !_modIssues.count) {
        UILabel *empty = mkLabel(SDVL(@"No external mods installed yet.", @"Chưa có mod nào ngoài mod hệ thống."), 13.5, UIFontWeightRegular, kInkSecondary);
        [_pane addArrangedSubview:mkGroupedCard(empty, UIEdgeInsetsMake(14, 14, 14, 14))];
        return;
    }

    // Mod Health & Conflict Diagnostics Card
    if (_modIssues.count) {
        NSInteger errCnt = 0, warnCnt = 0, infoCnt = 0;
        for (NSDictionary *it in _modIssues) {
            NSString *sev = it[@"severity"];
            if ([sev isEqualToString:@"error"]) errCnt++;
            else if ([sev isEqualToString:@"info"]) infoCnt++;
            else warnCnt++;
        }
        UIStackView *diagStack = mkVStack(8);
        UIStackView *dHdr = mkHStack(8);
        UIColor *hdrCol = (errCnt > 0) ? kTintRed : ((warnCnt > 0) ? kTintOrange : kTintBlue);
        NSString *hdrIcon = (errCnt > 0) ? @"exclamationmark.octagon.fill" : ((warnCnt > 0) ? @"exclamationmark.triangle.fill" : @"info.circle.fill");
        NSString *hdrText = nil;
        if (errCnt > 0 && warnCnt > 0) {
            hdrText = [NSString stringWithFormat:SDVL(@"Mod Diagnostics (%ld errors · %ld warnings)", @"Chẩn đoán Mod (%ld lỗi · %ld cảnh báo)"), (long)errCnt, (long)warnCnt];
        } else if (errCnt > 0) {
            hdrText = [NSString stringWithFormat:SDVL(@"Mod Diagnostics (%ld errors)", @"Chẩn đoán Mod (%ld lỗi)"), (long)errCnt];
        } else if (warnCnt > 0) {
            hdrText = [NSString stringWithFormat:SDVL(@"Mod Diagnostics (%ld warnings)", @"Chẩn đoán Mod (%ld cảnh báo)"), (long)warnCnt];
        } else {
            hdrText = [NSString stringWithFormat:SDVL(@"0%% JIT Notes (%ld)", @"Thông tin 0%% JIT (%ld)"), (long)infoCnt];
        }
        SDVAnimatedIconBadge *dIc = mkAnimatedIconBadge(hdrIcon, hdrCol, 24, (errCnt > 0 || warnCnt > 0) ? SDVIconAnimWiggle : SDVIconAnimPulse);
        UILabel *dTitle = mkLabel(hdrText, 13.5, UIFontWeightBold, hdrCol);
        [dHdr addArrangedSubview:dIc];
        [dHdr addArrangedSubview:dTitle];
        [diagStack addArrangedSubview:dHdr];

        for (NSUInteger idx = 0; idx < _modIssues.count; idx++) {
            NSDictionary *it = _modIssues[idx];
            BOOL isErr = [it[@"severity"] isEqualToString:@"error"];
            BOOL isInfo = [it[@"severity"] isEqualToString:@"info"];
            UIColor *col = isErr ? kTintRed : (isInfo ? kTintBlue : kTintOrange);
            NSString *rowIcon = isErr ? @"xmark.circle.fill" : (isInfo ? @"info.circle.fill" : @"exclamationmark.circle.fill");
            UIStackView *iRow = mkHStack(8);
            UIImageView *ic = [[UIImageView alloc] initWithImage:sfIcon(rowIcon, 15, UIImageSymbolWeightSemibold)];
            ic.tintColor = col;
            [ic setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
            UIStackView *iTxt = mkVStack(1.5);
            [iTxt addArrangedSubview:mkLabel(it[@"title"], 12.5, UIFontWeightSemibold, kInkPrimary)];
            [iTxt addArrangedSubview:mkLabel(it[@"detail"], 11.5, UIFontWeightRegular, kInkSecondary)];
            [iRow addArrangedSubview:ic];
            [iRow addArrangedSubview:iTxt];
            NSString *orphan = it[@"orphanFolder"];
            if (orphan.length) {
                SDVAppleButton *cleanBtn = mkIOSButton(SDVL(@"Clean", @"Dọn"), @"trash", [kTintRed colorWithAlphaComponent:0.14], kTintRed, 12, UIEdgeInsetsMake(5, 9, 5, 9));
                cleanBtn.tag = (NSInteger)idx;
                [cleanBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
                [cleanBtn addTarget:self action:@selector(cleanOrphanModFolderTapped:) forControlEvents:UIControlEventTouchUpInside];
                [iRow addArrangedSubview:cleanBtn];
            }
            UIView *iWrap = [UIView new];
            iWrap.backgroundColor = [col colorWithAlphaComponent:0.09];
            iWrap.layer.cornerRadius = 9;
            iWrap.layer.cornerCurve = kCACornerCurveContinuous;
            [iWrap addSubview:iRow];
            pinInsets(iRow, iWrap, UIEdgeInsetsMake(7, 9, 7, 9));
            [diagStack addArrangedSubview:iWrap];
        }
        UIView *dCard = mkGroupedCard(diagStack, UIEdgeInsetsMake(12, 13, 12, 13));
        dCard.layer.borderWidth = 0.8;
        dCard.layer.borderColor = [hdrCol colorWithAlphaComponent:0.35].CGColor;
        [_pane addArrangedSubview:dCard];
    } else if (_catalog.count) {
        UIStackView *okRow = mkHStack(7);
        UIImageView *okIc = [[UIImageView alloc] initWithImage:sfIcon(@"checkmark.shield.fill", 15, UIImageSymbolWeightSemibold)];
        okIc.tintColor = kTintGreen;
        [okIc setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
        [okRow addArrangedSubview:okIc];
        [okRow addArrangedSubview:mkLabel(SDVL(@"All mods healthy — no conflicts or missing dependencies.", @"Không phát hiện xung đột, thiếu phụ thuộc hay mod lỗi."), 12.5, UIFontWeightMedium, kInkSecondary)];
        [_pane addArrangedSubview:mkGroupedCard(okRow, UIEdgeInsetsMake(9, 13, 9, 13))];
    }

    NSMutableArray<UIView *> *rows = [NSMutableArray array];
    NSString *qLow = [[_modSearchQuery ?: @"" stringByTrimmingCharactersInSet:NSCharacterSet.whitespaceAndNewlineCharacterSet] lowercaseString];
    for (NSUInteger i = 0; i < _catalog.count; i++) {
        NSDictionary *m = _catalog[i];
        BOOL enabled = [m[@"enabled"] boolValue];
        BOOL sys = [m[@"protected"] boolValue];
        if (_modFilterMode == 1 && !enabled) continue;
        if (_modFilterMode == 2 && enabled) continue;
        if (qLow.length) {
            NSString *hay = [[NSString stringWithFormat:@"%@ %@ %@ %@", m[@"name"] ?: @"", m[@"author"] ?: @"", m[@"cleanFolder"] ?: @"", m[@"uniqueID"] ?: @""] lowercaseString];
            if (![hay containsString:qLow]) continue;
        }

        UIStackView *row = mkHStack(10);
        UIView *dot = mkLivePulseDot(enabled ? kTintGreen : kInkTertiary, 8.0, enabled);
        [row addArrangedSubview:dot];

        UIStackView *info = mkVStack(2);
        UIStackView *topLine = mkHStack(6);
        UILabel *nameLbl = mkLabel(m[@"name"], 14, UIFontWeightSemibold, enabled ? kInkPrimary : kInkSecondary);
        nameLbl.numberOfLines = 1;
        nameLbl.lineBreakMode = NSLineBreakByTruncatingTail;
        [topLine addArrangedSubview:nameLbl];
        [topLine addArrangedSubview:mkBadgePill([@"v" stringByAppendingString:m[@"version"]], kBgCardSubtle, kInkSecondary, 10.5)];
        if ([m[@"packCount"] integerValue] > 1) {
            [topLine addArrangedSubview:mkBadgePill([NSString stringWithFormat:SDVL(@"%@ packs", @"%@ gói"), m[@"packCount"]], [kTintBlue colorWithAlphaComponent:0.12], kTintBlue, 10.5)];
        }
        [topLine addArrangedSubview:[UIView new]];
        [info addArrangedSubview:topLine];

        NSString *author = m[@"author"];
        NSString *subText = author.length ? [NSString stringWithFormat:@"%@ · %@", author, m[@"cleanFolder"]] : m[@"cleanFolder"];
        UILabel *subLbl = mkLabel(subText, 12, UIFontWeightRegular, kInkSecondary);
        subLbl.numberOfLines = 1;
        subLbl.lineBreakMode = NSLineBreakByTruncatingTail;
        [info addArrangedSubview:subLbl];
        [row addArrangedSubview:info];

        if ([m[@"hasConfig"] boolValue]) {
            SDVAppleButton *cfgBtn = mkIOSButton(@"", @"slider.horizontal.3", [kTintBlue colorWithAlphaComponent:0.13], kTintBlue, 12.5, UIEdgeInsetsMake(7, 8, 7, 8));
            cfgBtn.layer.cornerRadius = 9;
            cfgBtn.tag = 9000 + (NSInteger)i;
            [cfgBtn addTarget:self action:@selector(openModConfigEditorTapped:) forControlEvents:UIControlEventTouchUpInside];
            [row addArrangedSubview:cfgBtn];
        }

        if (sys) {
            [row addArrangedSubview:mkBadgePill(SDVL(@"System", @"Hệ thống"), [kTintOrange colorWithAlphaComponent:0.14], kTintOrange, 11)];
        } else {
            UISwitch *sw = [UISwitch new];
            sw.on = enabled;
            sw.onTintColor = kTintGreen;
            sw.tag = (NSInteger)i;
            sw.transform = CGAffineTransformMakeScale(0.86, 0.86);
            [sw addTarget:self action:@selector(toggleModSwitch:) forControlEvents:UIControlEventValueChanged];
            [row addArrangedSubview:sw];

            SDVAppleButton *del = mkIOSButton(@"", @"trash.fill", [kTintRed colorWithAlphaComponent:0.12], kTintRed, 13, UIEdgeInsetsMake(7, 8, 7, 8));
            del.layer.cornerRadius = 9;
            del.tag = (NSInteger)i;
            [del addTarget:self action:@selector(askDeleteMod:) forControlEvents:UIControlEventTouchUpInside];
            [row addArrangedSubview:del];
        }
        [rows addObject:row];
    }
    if (rows.count) {
        [_pane addArrangedSubview:mkGroupedRows(rows, 32)];
    } else {
        [_pane addArrangedSubview:mkGroupedCard(mkLabel(SDVL(@"No mods match your search filter.", @"Không có Mod nào khớp bộ lọc tìm kiếm."), 13, UIFontWeightRegular, kInkSecondary), UIEdgeInsetsMake(12, 14, 12, 14))];
    }
}

// ============================================================
// TAB 2: SAVE MANAGER (Cross-Platform Import / Export / Slots)
// ============================================================
-(void)renderSavesTab {
    _savesList = sdvListSaves(_root.path);
    _quickSlotsList = sdvListQuickSavesAndSlots(_root.path);

    UIStackView *impBox = mkVStack(10);
    UIStackView *impHdr = mkHStack(10);
    [impHdr addArrangedSubview:mkAnimatedIconBadge(@"tray.and.arrow.down.fill", kTintOrange, 34, SDVIconAnimBreathe)];
    UIStackView *impTitleRow = mkHStack(4);
    [impTitleRow addArrangedSubview:mkLabel(SDVL(@"Import Save", @"Nhập File Save"), 15, UIFontWeightSemibold, kInkPrimary)];
    [impTitleRow addArrangedSubview:mkFeatureInfoButton(
        SDVL(@"Cross-Platform Save Importer", @"Nhập Save đa nền tảng"),
        SDVL(@"Supports saves from PC (Windows/macOS/Linux), Android (Mobile/SMAPI), and iOS (App Store/Arcade). Automatically normalizes APFS case, strips UTF-8 BOM & junk files, repairs missing SaveGameInfo, and backs up existing saves.",
             @"Hỗ trợ Save từ PC (Windows/macOS/Linux), Android (Mobile/SMAPI) & iOS (App Store/Arcade). Tự chuẩn hóa chữ hoa/thường APFS, bỏ BOM UTF-8, tạo SaveGameInfo nếu thiếu và sao lưu bản cũ."),
        @"tray.and.arrow.down.fill", kTintOrange)];
    [impTitleRow addArrangedSubview:[UIView new]];
    [impHdr addArrangedSubview:impTitleRow];
    [impBox addArrangedSubview:impHdr];

    UIStackView *btnRow = mkHStack(8);
    btnRow.distribution = UIStackViewDistributionFillEqually;
    SDVAppleButton *zipBtn = mkIOSButton(SDVL(@"Archive / XML", @"File nén / XML"), @"doc.zipper", kTintBlue, UIColor.whiteColor, 13, UIEdgeInsetsMake(10, 10, 10, 10));
    [zipBtn addTarget:self action:@selector(importSaveZipTapped) forControlEvents:UIControlEventTouchUpInside];
    SDVAppleButton *dirBtn = mkIOSButton(SDVL(@"Save Folder", @"Thư mục Save"), @"folder.badge.plus", [kTintOrange colorWithAlphaComponent:0.15], kTintOrange, 13, UIEdgeInsetsMake(10, 10, 10, 10));
    [dirBtn addTarget:self action:@selector(importSaveFolderTapped) forControlEvents:UIControlEventTouchUpInside];
    [btnRow addArrangedSubview:zipBtn];
    [btnRow addArrangedSubview:dirBtn];
    [impBox addArrangedSubview:btnRow];
    [_pane addArrangedSubview:mkGroupedCard(impBox, UIEdgeInsetsMake(13, 14, 13, 14))];

    UIStackView *secRow = mkHStack(6);
    [secRow addArrangedSubview:mkSectionTitle([NSString stringWithFormat:SDVL(@"Saves (%lu)", @"Danh sách Save (%lu)"), (unsigned long)_savesList.count])];
    [secRow addArrangedSubview:mkFeatureInfoButton(
        SDVL(@"Cross-Platform Save Export", @"Xuất File Save đa nền tảng"),
        SDVL(@"Tap Export .ZIP on any save to package a clean cross-platform archive compatible with PC, macOS, Linux, Android SMAPI, and iOS.",
             @"Bấm Xuất .ZIP để đóng gói chuẩn đa nền tảng tương thích PC, macOS, Linux, Android SMAPI & iOS rồi lưu ra Tệp / iCloud / AirDrop."),
        @"square.and.arrow.up", kTintBlue)];
    [secRow addArrangedSubview:[UIView new]];
    SDVAppleButton *refBtn = mkIOSButton(SDVL(@"Refresh", @"Làm mới"), @"arrow.clockwise", kBgCardSubtle, kTintBlue, 12, UIEdgeInsetsMake(5, 10, 5, 10));
    refBtn.layer.cornerRadius = 8;
    [refBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
    [refBtn addTarget:self action:@selector(refreshSavesTapped) forControlEvents:UIControlEventTouchUpInside];
    [secRow addArrangedSubview:refBtn];
    [_pane addArrangedSubview:secRow];

    if (!_savesList.count) {
        UILabel *empty = mkLabel(SDVL(@"No saves found in StardewValley/Saves yet.", @"Chưa có file Save nào trong StardewValley/Saves."), 13.5, UIFontWeightRegular, kInkSecondary);
        [_pane addArrangedSubview:mkGroupedCard(empty, UIEdgeInsetsMake(14, 14, 14, 14))];
    } else {
        NSMutableArray<UIView *> *rows = [NSMutableArray array];
        for (NSUInteger i = 0; i < _savesList.count; i++) {
            NSDictionary *sv = _savesList[i];
            UIStackView *row = mkHStack(10);
            [row addArrangedSubview:mkAnimatedIconBadge(@"leaf.fill", kTintGreen, 30, SDVIconAnimBreathe)];

            UIStackView *info = mkVStack(2);
            NSString *title = [NSString stringWithFormat:SDVL(@"%@ · %@ Farm", @"%@ · Nông trại %@"), sv[@"farmerName"], sv[@"farmName"]];
            [info addArrangedSubview:mkLabel(title, 13.5, UIFontWeightSemibold, kInkPrimary)];

            NSString *meta = [NSString stringWithFormat:SDVL(@"%@ %@, Year %@ · %@g · v%@ · %@", @"%@ · Ngày %@ · Năm %@ · %@g · v%@ · %@"),
                sv[@"season"], sv[@"day"], sv[@"year"], sv[@"money"], sv[@"gameVersion"], sv[@"sizeText"]];
            [info addArrangedSubview:mkLabel(meta, 11.5, UIFontWeightRegular, kInkSecondary)];

            NSMutableArray<NSString *> *tags = [NSMutableArray arrayWithObject:sv[@"folderName"]];
            BOOL needsFix = (![sv[@"hasInfo"] boolValue] || [sv[@"caseMismatch"] boolValue]);
            if ([sv[@"hasQuickSave"] boolValue]) [tags addObject:@"QuickSave"];
            if (![sv[@"hasInfo"] boolValue]) [tags addObject:SDVL(@"Missing SaveGameInfo", @"Thiếu SaveGameInfo")];
            if ([sv[@"caseMismatch"] boolValue]) [tags addObject:SDVL(@"Case mismatch", @"Lệch hoa/thường")];
            [info addArrangedSubview:mkLabel([tags componentsJoinedByString:@" · "], 11, UIFontWeightMedium, needsFix ? kTintOrange : kInkTertiary)];
            [row addArrangedSubview:info];

            if (needsFix) {
                SDVAppleButton *fixBtn = mkIOSButton(SDVL(@"Repair", @"Sửa"), @"wrench.and.screwdriver.fill", [kTintOrange colorWithAlphaComponent:0.15], kTintOrange, 12, UIEdgeInsetsMake(7, 9, 7, 9));
                fixBtn.layer.cornerRadius = 9;
                fixBtn.tag = 7200 + (NSInteger)i;
                [fixBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
                [fixBtn addTarget:self action:@selector(repairSaveTapped:) forControlEvents:UIControlEventTouchUpInside];
                [row addArrangedSubview:fixBtn];
            }

            SDVAppleButton *expBtn = mkIOSButton(SDVL(@"Export", @"Xuất .ZIP"), @"square.and.arrow.up", [kTintBlue colorWithAlphaComponent:0.13], kTintBlue, 12.5, UIEdgeInsetsMake(7, 10, 7, 10));
            expBtn.layer.cornerRadius = 9;
            expBtn.tag = 7000 + (NSInteger)i;
            [expBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
            [expBtn addTarget:self action:@selector(exportSaveTapped:) forControlEvents:UIControlEventTouchUpInside];
            [row addArrangedSubview:expBtn];

            SDVAppleButton *delBtn = mkIOSButton(@"", @"trash.fill", [kTintRed colorWithAlphaComponent:0.12], kTintRed, 12.5, UIEdgeInsetsMake(7, 8, 7, 8));
            delBtn.layer.cornerRadius = 9;
            delBtn.tag = 7500 + (NSInteger)i;
            [delBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
            [delBtn addTarget:self action:@selector(deleteSaveTapped:) forControlEvents:UIControlEventTouchUpInside];
            [row addArrangedSubview:delBtn];

            [rows addObject:row];
        }
        [_pane addArrangedSubview:mkGroupedRows(rows, 48)];
    }

    if (_quickSlotsList.count > 0) {
        UIStackView *qHdr = mkHStack(6);
        [qHdr addArrangedSubview:mkSectionTitle([NSString stringWithFormat:SDVL(@"QuickSave & SaveSlots (%lu)", @"QuickSave & 20 Ô Lưu (%lu)"), (unsigned long)_quickSlotsList.count])];
        [qHdr addArrangedSubview:mkFeatureInfoButton(
            SDVL(@"QuickSave & SaveSlots", @"Lưu nhanh & 20 Ô lưu"),
            SDVL(@"Manage mid-day QuickSaves and 20 SaveSlots directly — share as .ZIP or delete old snapshots without touching your main sleep save.",
                 @"Quản lý trực tiếp bản lưu giữa ngày (QuickSave) và 20 ô lưu nhanh (SaveSlots) mà không ảnh hưởng file Save chính khi đi ngủ."),
            @"bolt.fill", kTintPurple)];
        [qHdr addArrangedSubview:[UIView new]];
        [_pane addArrangedSubview:qHdr];

        NSMutableArray<UIView *> *qsRows = [NSMutableArray array];
        for (NSUInteger i = 0; i < _quickSlotsList.count; i++) {
            NSDictionary *qs = _quickSlotsList[i];
            BOOL isQs = [qs[@"kind"] isEqualToString:@"quicksave"];
            UIStackView *row = mkHStack(10);
            [row addArrangedSubview:mkAnimatedIconBadge(isQs ? @"bolt.fill" : @"clock.arrow.circlepath", isQs ? kTintPurple : kTintTeal, 28, isQs ? SDVIconAnimSparkle : SDVIconAnimSweep)];
            UIStackView *info = mkVStack(1.5);
            [info addArrangedSubview:mkLabel(qs[@"title"] ?: @"QuickSave", 13.5, UIFontWeightSemibold, kInkPrimary)];
            [info addArrangedSubview:mkLabel(qs[@"subtitle"] ?: @"", 11.5, UIFontWeightRegular, kInkSecondary)];
            [row addArrangedSubview:info];
            [row addArrangedSubview:[UIView new]];

            SDVAppleButton *shBtn = mkIOSButton(SDVL(@"Share", @"Chia sẻ"), @"square.and.arrow.up", [kTintBlue colorWithAlphaComponent:0.13], kTintBlue, 12, UIEdgeInsetsMake(6, 9, 6, 9));
            shBtn.layer.cornerRadius = 8.5;
            shBtn.tag = 7800 + (NSInteger)i;
            [shBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
            [shBtn addTarget:self action:@selector(shareQuickSlotTapped:) forControlEvents:UIControlEventTouchUpInside];
            [row addArrangedSubview:shBtn];

            SDVAppleButton *rmBtn = mkIOSButton(@"", @"trash.fill", [kTintRed colorWithAlphaComponent:0.12], kTintRed, 12, UIEdgeInsetsMake(6, 8, 6, 8));
            rmBtn.layer.cornerRadius = 8.5;
            rmBtn.tag = 7900 + (NSInteger)i;
            [rmBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
            [rmBtn addTarget:self action:@selector(deleteQuickSlotTapped:) forControlEvents:UIControlEventTouchUpInside];
            [row addArrangedSubview:rmBtn];
            [qsRows addObject:row];
        }
        [_pane addArrangedSubview:mkGroupedRows(qsRows, 46)];
    }
}

-(void)refreshSavesTapped {
    _savesList = sdvListSaves(_root.path);
    _quickSlotsList = sdvListQuickSavesAndSlots(_root.path);
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    [self renderAll:NO];
}

-(void)shareQuickSlotTapped:(UIButton *)btn {
    NSInteger idx = btn.tag - 7800;
    if (idx < 0 || idx >= (NSInteger)_quickSlotsList.count) return;
    NSDictionary *qs = _quickSlotsList[(NSUInteger)idx];
    NSString *targetPath = qs[@"path"];
    if (!targetPath.length || ![fm() fileExistsAtPath:targetPath]) return;

    __block NSURL *shareUrl = nil;
    [self work:SDVL(@"Preparing export…", @"Đang chuẩn bị tệp chia sẻ…") action:^{
        if (!dir(targetPath)) {
            shareUrl = [NSURL fileURLWithPath:targetPath];
        } else {
            NSString *expDir = join(NSTemporaryDirectory(), @"GardenSaveExports");
            mkdirs(expDir);
            NSString *zipName = [NSString stringWithFormat:@"%@.zip", sanitizeFolderName(qs[@"title"] ?: @"SaveSlot", @"SaveSlot")];
            NSString *zipPath = join(expDir, zipName);
            sdvRemoveItemQuiet(zipPath);
            mz_zip_archive z = {0};
            if (mz_zip_writer_init_file(&z, zipPath.fileSystemRepresentation, 0)) {
                @try {
                    for (NSString *rel in files(targetPath)) {
                        NSData *d = [NSData dataWithContentsOfFile:join(targetPath, rel)];
                        if (d.length) {
                            mz_zip_writer_add_mem(&z, rel.UTF8String, d.bytes, d.length, MZ_DEFAULT_COMPRESSION);
                        }
                    }
                    mz_zip_writer_finalize_archive(&z);
                    shareUrl = [NSURL fileURLWithPath:zipPath];
                } @finally {
                    mz_zip_writer_end(&z);
                }
            }
        }
    } done:^{
        if (!shareUrl) return;
        UIActivityViewController *avc = [[UIActivityViewController alloc] initWithActivityItems:@[shareUrl] applicationActivities:nil];
        [self presentSafely:avc];
    }];
}

-(void)deleteQuickSlotTapped:(UIButton *)btn {
    NSInteger idx = btn.tag - 7900;
    if (idx < 0 || idx >= (NSInteger)_quickSlotsList.count) return;
    NSDictionary *qs = _quickSlotsList[(NSUInteger)idx];
    NSString *targetPath = qs[@"path"];
    NSString *title = qs[@"title"] ?: @"QuickSave";
    if (!targetPath.length) return;

    UIAlertController *al = [UIAlertController alertControllerWithTitle:SDVL(@"Delete QuickSave?", @"Xóa mốc lưu nhanh?")
                                                                message:[NSString stringWithFormat:SDVL(@"Delete \"%@\"? Your main sleep save remains untouched.", @"Xóa \"%@\"? File Save chính khi đi ngủ vẫn giữ nguyên 100%%."), title]
                                                         preferredStyle:UIAlertControllerStyleAlert];
    [al addAction:[UIAlertAction actionWithTitle:SDVL(@"Cancel", @"Hủy") style:UIAlertActionStyleCancel handler:nil]];
    [al addAction:[UIAlertAction actionWithTitle:SDVL(@"Delete", @"Xóa") style:UIAlertActionStyleDestructive handler:^(UIAlertAction *a) {
        (void)a;
        sdvRemoveItemQuiet(targetPath);
        self->_savesList = sdvListSaves(self->_root.path);
        self->_quickSlotsList = sdvListQuickSavesAndSlots(self->_root.path);
        self->_message = [NSString stringWithFormat:SDVL(@"Deleted %@.", @"Đã xóa %@."), title];
        self->_messageIsError = NO;
        [self renderAll:NO];
    }]];
    [self presentSafely:al];
}

-(void)importSaveZipTapped {
    _choosingFolder = NO; _importingGameData = NO; _importingSave = YES; _appendPick = NO;
    [self picker:sdvAllArchivePickerTypes() copy:YES multi:YES];
}

-(void)importSaveFolderTapped {
    _choosingFolder = NO; _importingGameData = NO; _importingSave = YES; _appendPick = NO;
    [self picker:@[UTTypeFolder] copy:NO multi:NO];
}

-(void)repairSaveTapped:(UIButton *)btn {
    NSInteger idx = btn.tag - 7200;
    if (idx < 0 || idx >= (NSInteger)_savesList.count) return;
    NSDictionary *sv = _savesList[(NSUInteger)idx];
    NSString *folderPath = sv[@"folderPath"];
    NSString *folderName = sv[@"folderName"];
    __block NSString *detail = nil;
    [self work:SDVL(@"Repairing save…", @"Đang chuẩn hóa File Save…") action:^{
        detail = sdvRepairSaveFolder(folderPath);
        self->_savesList = sdvListSaves(self->_root.path);
    } done:^{
        self->_message = [NSString stringWithFormat:SDVL(@"Repaired %@ (%@).", @"Đã chuẩn hóa Save %@ (%@)."), folderName, detail ?: @"OK"];
        self->_messageIsError = NO;
        [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeSuccess];
        [self renderAll:NO];
    }];
}

-(void)exportSaveTapped:(UIButton *)btn {
    NSInteger idx = btn.tag - 7000;
    if (idx < 0 || idx >= (NSInteger)_savesList.count) return;
    NSDictionary *sv = _savesList[(NSUInteger)idx];
    NSString *folderPath = sv[@"folderPath"];
    NSString *label = [NSString stringWithFormat:@"%@ (%@)", sv[@"farmerName"], sv[@"folderName"]];

    UIAlertController *sheet = [UIAlertController alertControllerWithTitle:SDVL(@"Export Format", @"Chọn định dạng Xuất Save")
                                                                   message:label
                                                            preferredStyle:UIAlertControllerStyleActionSheet];
    __weak typeof(self) weakSelf = self;
    void (^runExport)(NSInteger) = ^(NSInteger mode) {
        __strong typeof(weakSelf) s = weakSelf;
        if (!s) return;
        __block NSURL *zipUrl = nil;
        [s work:SDVL(@"Packaging Save (.ZIP)…", @"Đang đóng gói File Save (.ZIP)…") action:^{
            zipUrl = sdvExportSaveToZip(folderPath, s->_root.path, mode);
        } done:^{
            if (!zipUrl) return;
            UIActivityViewController *avc = [[UIActivityViewController alloc] initWithActivityItems:@[zipUrl] applicationActivities:nil];
            avc.completionWithItemsHandler = ^(UIActivityType activityType, BOOL completed, NSArray *returnedItems, NSError *activityError) {
                (void)activityType; (void)returnedItems; (void)activityError;
                if (completed) {
                    s->_message = [NSString stringWithFormat:SDVL(@"Exported \"%@\"!", @"Đã xuất File Save \"%@\"!"), zipUrl.lastPathComponent];
                    s->_messageIsError = NO;
                    [s renderAll:NO];
                }
            };
            [s presentSafely:avc];
        }];
    };

    [sheet addAction:[UIAlertAction actionWithTitle:SDVL(@"Cross-Platform Standard (PC / Mac / Linux / Android / iOS)", @"Đa nền tảng chuẩn (PC / Mac / Linux / Android / iOS)") style:UIAlertActionStyleDefault handler:^(UIAlertAction *a) { (void)a; runExport(0); }]];
    [sheet addAction:[UIAlertAction actionWithTitle:SDVL(@"Garden Launcher Backup (Includes QuickSave)", @"Sao lưu Garden Launcher (Kèm QuickSave)") style:UIAlertActionStyleDefault handler:^(UIAlertAction *a) { (void)a; runExport(1); }]];
    [sheet addAction:[UIAlertAction actionWithTitle:SDVL(@"Vanilla Mobile Compatible (App Store / Android)", @"Tương thích Mobile gốc (App Store / Android)") style:UIAlertActionStyleDefault handler:^(UIAlertAction *a) { (void)a; runExport(2); }]];
    [sheet addAction:[UIAlertAction actionWithTitle:SDVL(@"Cancel", @"Hủy") style:UIAlertActionStyleCancel handler:nil]];
    [self presentSafely:sheet];
}

-(void)deleteSaveTapped:(UIButton *)btn {
    NSInteger idx = btn.tag - 7500;
    if (idx < 0 || idx >= (NSInteger)_savesList.count) return;
    NSDictionary *sv = _savesList[(NSUInteger)idx];
    NSString *folderPath = sv[@"folderPath"];
    NSString *folderName = sv[@"folderName"];

    UIAlertController *al = [UIAlertController alertControllerWithTitle:SDVL(@"Delete Save?", @"Xóa File Save?")
                                                                message:[NSString stringWithFormat:SDVL(@"Permanently delete \"%@ (%@)\" including its QuickSaves? Export first if you want a backup.", @"Xóa vĩnh viễn Save \"%@ (%@)\" (kèm QuickSave)? Nên xuất .ZIP trước khi xóa."), sv[@"farmerName"], folderName]
                                                         preferredStyle:UIAlertControllerStyleAlert];
    [al addAction:[UIAlertAction actionWithTitle:SDVL(@"Cancel", @"Hủy") style:UIAlertActionStyleCancel handler:nil]];
    [al addAction:[UIAlertAction actionWithTitle:SDVL(@"Delete", @"Xóa") style:UIAlertActionStyleDestructive handler:^(UIAlertAction *a) {
        (void)a;
        [self work:SDVL(@"Deleting save…", @"Đang xóa Save…") action:^{
            sdvDeleteSaveFolder(folderPath, self->_root.path);
        } done:^{
            self->_savesList = sdvListSaves(self->_root.path);
            self->_quickSlotsList = sdvListQuickSavesAndSlots(self->_root.path);
            self->_message = [NSString stringWithFormat:SDVL(@"Deleted save %@.", @"Đã xóa File Save %@."), folderName];
            self->_messageIsError = NO;
            [self renderAll:NO];
        }];
    }]];
    [self presentSafely:al];
}

// ============================================================
// TAB 3: CONTROLS, HUD, PC KEYS & ENGINE (Animated Icons + ⓘ)
// ============================================================
-(UIView *)mkSliderRow:(NSString *)title min:(float)lo max:(float)hi val:(float)val valText:(NSString *)valText tag:(NSInteger)tag info:(NSString *)infoBody icon:(NSString *)sym color:(UIColor *)col {
    UIStackView *box = mkVStack(4);
    UIStackView *hdr = mkHStack(6);
    if (sym.length) [hdr addArrangedSubview:mkSettingsIconBadge(sym, col ?: kTintBlue, 24)];
    UILabel *tLbl = mkLabel(title, 13.5, UIFontWeightRegular, kInkPrimary);
    tLbl.numberOfLines = 1;
    tLbl.lineBreakMode = NSLineBreakByTruncatingTail;
    [hdr addArrangedSubview:tLbl];
    if (infoBody.length) [hdr addArrangedSubview:mkFeatureInfoButton(title, infoBody, sym ?: @"slider.horizontal.3", col ?: kTintBlue)];
    [hdr addArrangedSubview:[UIView new]];
    UILabel *vl = mkLabel(valText, 13, UIFontWeightSemibold, kTintBlue);
    vl.font = iosMonoDigits(13, UIFontWeightSemibold);
    vl.textAlignment = NSTextAlignmentRight;
    [hdr addArrangedSubview:vl];
    _sliderLabels[@(tag)] = vl;

    UISlider *sl = [UISlider new];
    sl.minimumValue = lo;
    sl.maximumValue = hi;
    sl.value = val;
    sl.minimumTrackTintColor = kTintBlue;
    sl.tag = tag;
    [sl addTarget:self action:@selector(sliderChanged:) forControlEvents:UIControlEventValueChanged];
    [sl addTarget:self action:@selector(sliderEnded:) forControlEvents:UIControlEventTouchUpInside | UIControlEventTouchUpOutside | UIControlEventTouchCancel];

    [box addArrangedSubview:hdr];
    [box addArrangedSubview:sl];
    return box;
}

-(UIView *)mkSettingsSwitchRow:(NSString *)title icon:(NSString *)sym color:(UIColor *)col on:(BOOL)on tag:(NSInteger)tag info:(NSString *)infoBody {
    UIStackView *row = mkHStack(9);
    SDVAnimatedIconBadge *badge = nil;
    if (sym.length) {
        badge = mkAnimatedIconBadge(sym, col ?: kTintBlue, 28, sdvInferIconAnimStyle(sym));
        [row addArrangedSubview:badge];
    }
    UILabel *tLbl = mkLabel(title, 13.5, UIFontWeightRegular, kInkPrimary);
    tLbl.numberOfLines = 1;
    tLbl.adjustsFontSizeToFitWidth = YES;
    tLbl.minimumScaleFactor = 0.85;
    [row addArrangedSubview:tLbl];
    if (infoBody.length) {
        [row addArrangedSubview:mkFeatureInfoButton(title, infoBody, sym ?: @"info.circle.fill", col ?: kTintBlue)];
    }
    [row addArrangedSubview:[UIView new]];
    UISwitch *sw = [UISwitch new];
    sw.on = on;
    sw.onTintColor = kTintGreen;
    sw.tag = tag;
    sw.transform = CGAffineTransformMakeScale(0.86, 0.86);
    if (badge) objc_setAssociatedObject(sw, "sdvRowBadge", badge, OBJC_ASSOCIATION_ASSIGN);
    [sw addTarget:self action:@selector(uiSwitchChanged:) forControlEvents:UIControlEventValueChanged];
    [row addArrangedSubview:sw];
    return row;
}

-(void)languageSegChanged:(UISegmentedControl *)seg {
    NSString *code = (seg.selectedSegmentIndex == 1) ? @"vi" : @"en";
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    sdvSetLauncherLanguage(code, YES);
}

-(void)renderUiStudioTab {
    if (!_uiCfg) _uiCfg = [SDVUiConfig loadFromDocuments:_root.path];
    _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];

    UISegmentedControl *topSecSeg = [[UISegmentedControl alloc] initWithItems:@[
        SDVL(@"Controls", @"Điều khiển"),
        SDVL(@"HUD & Menu", @"Giao diện"),
        SDVL(@"PC Keys", @"Phím PC"),
        SDVL(@"Engine", @"Hiệu năng")
    ]];
    topSecSeg.selectedSegmentIndex = MAX(0, MIN(3, _ctrlSectionTab));
    [topSecSeg addTarget:self action:@selector(ctrlSectionChanged:) forControlEvents:UIControlEventValueChanged];
    [_pane addArrangedSubview:topSecSeg];

    if (_ctrlSectionTab == 0) {
        // ==================== SUBTAB 0: CONTROLS & COMBAT ====================
        [_pane addArrangedSubview:mkSectionTitle(SDVL(@"Controller", @"Tay cầm ngoài"))];
        {
            UIStackView *gpCard = mkVStack(6);
            UIView *gpSw = [self mkSettingsSwitchRow:SDVL(@"Pure Gamepad Mode", @"Chế độ Tay cầm thuần")
                                                icon:@"gamecontroller.fill"
                                               color:kTintPurple
                                                  on:_mobileCfg.pureGamepadMode
                                                 tag:54
                                                info:SDVL(@"Completely disables virtual touch overlays at launch so your fingers never misfire while using a physical controller (Backbone, GameSir, Xbox, DualSense, Switch). Keeps CoreHaptics rumble, SnappyMenus, LB/RB tab & inventory switching, drag/swap/drop, and R-Stick cursor. Reopen the app after changing.",
                                                          @"Ngắt hoàn toàn lớp cảm ứng ảo ngay từ lúc khởi động để không chạm nhầm khi dùng tay cầm (Backbone, GameSir, Xbox, DualSense, Switch). Giữ nguyên rung CoreHaptics, SnappyMenus, chuyển tab/khung rương bằng LB/RB và con trỏ R-Stick. Mở lại app sau khi đổi.")];
            [gpCard addArrangedSubview:gpSw];
            [_pane addArrangedSubview:mkGroupedCard(gpCard, UIEdgeInsetsMake(10, 14, 10, 14))];
        }

        [_pane addArrangedSubview:mkSectionTitle(SDVL(@"Touch Mode", @"Điều khiển cảm ứng"))];
        UIStackView *mcTop = mkVStack(8);
        UIStackView *mcHdr = mkHStack(8);
        [mcHdr addArrangedSubview:mkAnimatedIconBadge(@"hand.point.up.left.fill", kTintBlue, 28, SDVIconAnimWiggle)];
        [mcHdr addArrangedSubview:mkLabel(SDVL(@"Control Scheme", @"Kiểu điều khiển"), 14, UIFontWeightSemibold, kInkPrimary)];
        [mcHdr addArrangedSubview:mkFeatureInfoButton(
            SDVL(@"Touch Control Schemes", @"4 Chế độ cảm ứng"),
            SDVL(@"• Invisible: Floating left joystick + invisible right USE/ACT bars.\n• 2-Button: Minimal visible pixel joystick + USE/ACT badges.\n• Tap-to-Move: A* pathfinding, swipe to harvest, hold to charge tools, tap player to eat/dismount.\n• Hybrid: Tap-to-Move combined with invisible joystick & bars.",
                 @"• Vô hình: Joystick động bên trái + 2 thanh ẩn bên phải (USE / ACT).\n• 2 Nút: Hiện Joystick & 2 nút huy hiệu Pixel tối giản.\n• Chạm đi: Tìm đường A*, kéo lướt thu hoạch, giữ gồng công cụ, chạm người ăn đồ/xuống ngựa.\n• Kết hợp: Vừa Chạm đi A* vừa kéo Joystick vô hình."),
            @"hand.point.up.left.fill", kTintBlue)];
        [mcHdr addArrangedSubview:[UIView new]];
        [mcHdr addArrangedSubview:mkBadgePill(SDVL(@"Live", @"Tức thì"), [kTintBlue colorWithAlphaComponent:0.14], kTintBlue, 11)];
        [mcTop addArrangedSubview:mcHdr];

        NSInteger effMode = (_mobileCfg.mode >= 1 && _mobileCfg.mode <= 4) ? _mobileCfg.mode : 1;
        UISegmentedControl *mcSeg = [[UISegmentedControl alloc] initWithItems:@[
            SDVL(@"Invisible", @"Vô hình"),
            SDVL(@"2-Button", @"2 Nút"),
            SDVL(@"Tap-to-Move", @"Chạm đi"),
            SDVL(@"Hybrid", @"Kết hợp")
        ]];
        mcSeg.selectedSegmentIndex = effMode - 1;
        [mcSeg addTarget:self action:@selector(mobileModeChanged:) forControlEvents:UIControlEventValueChanged];
        [mcTop addArrangedSubview:mcSeg];

        NSMutableArray<UIView *> *modeRows = [NSMutableArray arrayWithObject:mcTop];
        {
            UIStackView *editRow = mkHStack(8);
            [editRow addArrangedSubview:mkAnimatedIconBadge(@"slider.horizontal.below.rectangle", kTintBlue, 28, SDVIconAnimBreathe)];
            [editRow addArrangedSubview:mkLabel(SDVL(@"Touch Layout Editor", @"Chỉnh bố cục trực tiếp"), 13.5, UIFontWeightMedium, kInkPrimary)];
            [editRow addArrangedSubview:mkFeatureInfoButton(
                SDVL(@"Touch Layout Editor", @"Chỉnh bố cục trực tiếp"),
                SDVL(@"Drag any touch zone or corner handle directly on top of the game screen to customize positions and sizes.",
                     @"Kéo di chuyển và kéo góc (+) trực tiếp trên màn hình game để chỉnh vị trí & kích thước vùng chạm."),
                @"slider.horizontal.below.rectangle", kTintBlue)];
            [editRow addArrangedSubview:[UIView new]];
            SDVAppleButton *editBtn = mkIOSButton(SDVL(@"Edit Layout", @"Edit Layout"), @"arrow.up.left.and.down.right.and.arrow.up.right.and.down.left", kTintBlue, UIColor.whiteColor, 12.5, UIEdgeInsetsMake(7, 11, 7, 11));
            [editBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
            [editBtn addTarget:self action:@selector(enterMobileEditLayoutTapped) forControlEvents:UIControlEventTouchUpInside];
            [editRow addArrangedSubview:editBtn];
            [modeRows addObject:editRow];
        }
        [_pane addArrangedSubview:mkGroupedRows(modeRows, 48)];

        [_pane addArrangedSubview:mkSectionTitle(SDVL(@"Feel & Layout", @"Bố cục & Cảm giác tay"))];
        NSMutableArray<UIView *> *feelRows = [NSMutableArray array];
        [feelRows addObject:[self mkSliderRow:SDVL(@"Button Scale", @"Kích thước nút") min:0.75f max:1.45f val:_mobileCfg.buttonScale valText:[NSString stringWithFormat:@"%d%%", (int)roundf(_mobileCfg.buttonScale * 100)] tag:17 info:SDVL(@"Adjusts the size of touch buttons and joystick hit zones.", @"Điều chỉnh kích thước các nút và vùng chạm trên màn hình.") icon:@"arrow.up.left.and.arrow.down.right" color:kTintBlue]];
        [feelRows addObject:[self mkSliderRow:SDVL(@"Button Opacity", @"Độ rõ nút Pixel") min:0.25f max:1.00f val:_mobileCfg.pixelOpacity valText:[NSString stringWithFormat:@"%d%%", (int)roundf(_mobileCfg.pixelOpacity * 100)] tag:20 info:SDVL(@"Controls transparency of visible pixel buttons.", @"Chỉnh độ trong suốt của bộ nút Pixel hiển thị.") icon:@"circle.lefthalf.filled" color:kTintIndigo]];
        if (effMode != 3) {
            [feelRows addObject:[self mkSliderRow:SDVL(@"Joystick Deadzone", @"Vùng chết Joystick") min:0.05f max:0.25f val:_mobileCfg.joyDeadzone valText:[NSString stringWithFormat:@"%d%%", (int)roundf(_mobileCfg.joyDeadzone * 100)] tag:21 info:SDVL(@"Minimum thumb movement before walking starts. Higher values reduce accidental drift.", @"Khoảng dịch chuyển tối thiểu của ngón tay trước khi nhân vật đi, tránh rung nhẹ.") icon:@"scope" color:kTintPurple]];
            [feelRows addObject:[self mkSettingsSwitchRow:SDVL(@"Swap Action Buttons", @"Đổi vị trí nút USE / ACT") icon:@"arrow.left.arrow.right" color:kTintPurple on:_mobileCfg.swapRightButtons tag:35 info:SDVL(@"Swaps the USE (tool/attack) and ACT (interact) buttons on the right side.", @"Hoán đổi vị trí giữa nút Đánh/Dùng công cụ (USE) và nút Tương tác (ACT).")]];
            [feelRows addObject:[self mkSettingsSwitchRow:SDVL(@"Left-Handed Layout", @"Bố cục tay trái") icon:@"hand.raised.fingers.spread.fill" color:kTintPurple on:_mobileCfg.leftHandedMobile tag:51 info:SDVL(@"Mirrors touch controls: joystick on the right, action buttons on the left.", @"Đảo ngược 1 chạm: Joystick sang bên phải, nút hành động sang bên trái.")]];
        }
        if (effMode == 1 || effMode == 4) {
            [feelRows addObject:[self mkSettingsSwitchRow:SDVL(@"Touch Feedback Flash", @"Chớp khung khi chạm") icon:@"circle.dashed" color:kTintIndigo on:_mobileCfg.showTouchHint tag:33 info:SDVL(@"Shows a subtle outline flash where you tap in Invisible / Hybrid mode.", @"Hiện khung mờ nháy nhẹ tại vị trí ngón tay khi chạm ở chế độ Vô hình / Kết hợp.")]];
        }
        [feelRows addObject:[self mkSettingsSwitchRow:SDVL(@"Pinch-to-Zoom", @"Chụm 2 ngón phóng to/nhỏ") icon:@"arrow.up.left.and.arrow.down.right" color:kTintBlue on:_mobileCfg.pinchZoom tag:32 info:SDVL(@"Pinch with two fingers anywhere in-game to smoothly zoom the camera in or out.", @"Dùng 2 ngón chụm hoặc mở ngay trên màn hình game để phóng to/thu nhỏ camera.")]];
        [feelRows addObject:[self mkSettingsSwitchRow:SDVL(@"Auto-Hide on External Input", @"Tự ẩn nút khi dùng Tay cầm/Phím") icon:@"gamecontroller.fill" color:kTintPurple on:_mobileCfg.autoHideOnGamepad tag:50 info:SDVL(@"Automatically hides on-screen touch overlays whenever a controller, keyboard, or mouse is active.", @"Tự động ẩn bộ nút cảm ứng ảo ngay khi phát hiện tín hiệu từ tay cầm, bàn phím hoặc chuột ngoài.")]];
        [_pane addArrangedSubview:mkGroupedRows(feelRows, 48)];

        [_pane addArrangedSubview:mkSectionTitle(SDVL(@"Auto-Assist & Combat", @"Tự động & Chiến đấu"))];
        [_pane addArrangedSubview:mkGroupedRows(@[
            [self mkSettingsSwitchRow:SDVL(@"Auto-Tool", @"Tự chọn công cụ (Auto-Tool)") icon:@"hammer.fill" color:kTintOrange on:_mobileCfg.autoTool tag:30 info:SDVL(@"Automatically switches to the right tool for trees, rocks, weeds, crops, animals, and panning spots.", @"Tự động chọn đúng Rìu, Cuốc, Liềm, Bình tưới, Xô sữa, Đãi vàng theo mục tiêu bạn chạm.")],
            [self mkSettingsSwitchRow:SDVL(@"Auto-Repeat", @"Tự bổ / đào liên tục") icon:@"repeat.circle.fill" color:kTintOrange on:_mobileCfg.autoRepeat tag:41 info:SDVL(@"Tap a tree or boulder once to keep chopping or mining until it breaks.", @"Chạm 1 lần vào cây hoặc đá để tự bổ/đào liên tục cho đến khi vỡ.")],
            [self mkSettingsSwitchRow:SDVL(@"Restore Previous Tool", @"Trả lại vật cầm ban đầu") icon:@"arrow.uturn.backward.circle.fill" color:kTintIndigo on:_mobileCfg.restoreToolAfterAuto tag:42 info:SDVL(@"Switches back to whatever item you held before Auto-Tool triggered.", @"Tự đổi trả lại vật phẩm/vũ khí bạn đang cầm trước khi Auto-Tool kích hoạt.")],
            [self mkSettingsSwitchRow:SDVL(@"Auto-Attack", @"Tự động đánh quái") icon:@"bolt.shield.fill" color:kTintRed on:_mobileCfg.autoAttack tag:31 info:SDVL(@"Automatically swings your melee weapon when monsters step within range.", @"Tự động vung vũ khí đánh quái khi quái vật tiến vào tầm đánh trong Mỏ / Hang Sọ.")],
            [self mkSettingsSwitchRow:SDVL(@"Special Move Button (SPEC)", @"Nút chiêu đặc biệt (SPEC)") icon:@"shield.lefthalf.filled" color:kTintRed on:_mobileCfg.showSpecButton tag:43 info:SDVL(@"Shows a dedicated button for sword parry, club slam, and dagger flurry.", @"Hiện nút riêng kích hoạt chiêu đặc biệt: đỡ Kiếm, đập Búa hoặc đâm liên hoàn Dao găm.")],
            [self mkSettingsSwitchRow:SDVL(@"Auto Combat Mode", @"Tự sang Joystick trong Mỏ") icon:@"flame.fill" color:kTintRed on:_mobileCfg.autoCombatMode tag:44 info:SDVL(@"Switches Tap-to-Move into Joystick mode inside Mines, Skull Cavern, and Volcano with a quick CTL toggle.", @"Tự chuyển sang Joystick khi vào Hầm mỏ / Hang Sọ / Núi lửa kèm nút chuyển nhanh CTL.")]
        ], 48)];

    } else if (_ctrlSectionTab == 1) {
        // ==================== SUBTAB 1: HUD & MENU ====================
        [_pane addArrangedSubview:mkSectionTitle(SDVL(@"Vertical Mobile Toolbar", @"Thanh Item dọc Mobile"))];
        NSMutableArray<UIView *> *tbRows = [NSMutableArray array];
        [tbRows addObject:[self mkSettingsSwitchRow:SDVL(@"Vertical 36-Slot Toolbar", @"Bật thanh Item dọc 36 ô") icon:@"sidebar.left" color:kTintBlue on:_mobileCfg.verticalToolbar tag:48 info:SDVL(@"Replaces the horizontal PC hotbar with a scrollable Mobile-style vertical toolbar that automatically avoids clock & touch buttons.", @"Thay thanh ngang PC bằng thanh item dọc cuộn mượt kiểu Mobile, tự căn giữa icon & tự né đồng hồ/nút bấm.")]];

        {
            UIStackView *sideRow = mkHStack(10);
            [sideRow addArrangedSubview:mkAnimatedIconBadge(@"rectangle.lefthalf.inset.filled", kTintIndigo, 28, SDVIconAnimBreathe)];
            [sideRow addArrangedSubview:mkLabel(SDVL(@"Screen Edge", @"Vị trí cạnh"), 13.5, UIFontWeightMedium, kInkPrimary)];
            [sideRow addArrangedSubview:[UIView new]];
            UISegmentedControl *sideSeg = [[UISegmentedControl alloc] initWithItems:@[SDVL(@"Left", @"Trái"), SDVL(@"Right", @"Phải")]];
            sideSeg.selectedSegmentIndex = (_mobileCfg.toolbarSide == 1) ? 1 : 0;
            [sideSeg setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
            [sideSeg addTarget:self action:@selector(toolbarSideChanged:) forControlEvents:UIControlEventValueChanged];
            [sideRow addArrangedSubview:sideSeg];
            [tbRows addObject:sideRow];
        }

        {
            UIStackView *colRow = mkHStack(10);
            [colRow addArrangedSubview:mkAnimatedIconBadge(@"square.grid.2x2.fill", kTintPurple, 28, SDVIconAnimBreathe)];
            [colRow addArrangedSubview:mkLabel(SDVL(@"Columns", @"Số cột"), 13.5, UIFontWeightMedium, kInkPrimary)];
            [colRow addArrangedSubview:[UIView new]];
            UISegmentedControl *colSeg = [[UISegmentedControl alloc] initWithItems:@[@"1", @"2", @"3"]];
            colSeg.selectedSegmentIndex = MAX(0, MIN(2, _mobileCfg.toolbarColumns - 1));
            [colSeg setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
            [colSeg addTarget:self action:@selector(toolbarColumnsChanged:) forControlEvents:UIControlEventValueChanged];
            [colRow addArrangedSubview:colSeg];
            [tbRows addObject:colRow];
        }

        NSString *tbRowsTxt = (_mobileCfg.toolbarVisibleRows <= 0)
            ? SDVL(@"Auto", @"Tự động")
            : [NSString stringWithFormat:@"%ld", (long)_mobileCfg.toolbarVisibleRows];
        float tbRowsVal = (_mobileCfg.toolbarVisibleRows <= 0) ? 3.0f : (float)_mobileCfg.toolbarVisibleRows;
        [tbRows addObject:[self mkSliderRow:SDVL(@"Visible Slots / Column", @"Số ô hiển thị / cột") min:3.0f max:12.0f val:tbRowsVal valText:tbRowsTxt tag:24 info:SDVL(@"Set how many inventory slots appear per column, or leave at Auto to fill screen height.", @"Chọn số ô hiển thị trên mỗi cột hoặc để Tự động tràn theo chiều cao màn hình.") icon:@"list.number" color:kTintBlue]];
        [tbRows addObject:[self mkSliderRow:SDVL(@"Slot Size", @"Kích thước ô item") min:0.55f max:1.50f val:_mobileCfg.toolbarSize valText:[NSString stringWithFormat:@"%d%%", (int)roundf(_mobileCfg.toolbarSize * 100)] tag:22 info:nil icon:@"rectangle.resize" color:kTintIndigo]];
        [tbRows addObject:[self mkSliderRow:SDVL(@"Toolbar Opacity", @"Độ mờ thanh item") min:0.20f max:1.00f val:_mobileCfg.toolbarOpacity valText:[NSString stringWithFormat:@"%d%%", (int)roundf(_mobileCfg.toolbarOpacity * 100)] tag:23 info:nil icon:@"circle.lefthalf.filled" color:kTintPurple]];

        {
            UIStackView *edRow = mkHStack(8);
            [edRow addArrangedSubview:mkAnimatedIconBadge(@"arrow.up.left.and.down.right.and.arrow.up.right.and.down.left", kTintBlue, 28, SDVIconAnimBreathe)];
            [edRow addArrangedSubview:mkLabel(SDVL(@"Drag & Resize Toolbar", @"Kéo & chỉnh cỡ trực tiếp"), 13.5, UIFontWeightMedium, kInkPrimary)];
            [edRow addArrangedSubview:[UIView new]];
            SDVAppleButton *edBtn = mkIOSButton(@"Edit Layout", @"slider.horizontal.below.rectangle", kTintBlue, UIColor.whiteColor, 12.5, UIEdgeInsetsMake(7, 11, 7, 11));
            [edBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
            [edBtn addTarget:self action:@selector(editToolbarLayoutTapped) forControlEvents:UIControlEventTouchUpInside];
            [edRow addArrangedSubview:edBtn];
            [tbRows addObject:edRow];
        }
        [_pane addArrangedSubview:mkGroupedRows(tbRows, 48)];

        [_pane addArrangedSubview:mkSectionTitle(SDVL(@"HUD & Utilities (Custom Self-Made UI)", @"Thanh tiện ích HUD (UI Tự Làm)"))];
        {
            NSMutableArray<UIView *> *hudRows = [NSMutableArray array];

            // Live Custom HUD Preview Card
            UIStackView *pvBox = mkVStack(6);
            UIStackView *pvHdr = mkHStack(6);
            [pvHdr addArrangedSubview:mkAnimatedIconBadge(@"paintpalette.fill", kTintOrange, 26, SDVIconAnimWiggle)];
            [pvHdr addArrangedSubview:mkLabel(SDVL(@"Live HUD Preview", @"Xem trước HUD trực tiếp"), 13.5, UIFontWeightSemibold, kInkPrimary)];
            [pvHdr addArrangedSubview:[UIView new]];
            _hudPreviewMetaLbl = mkLabel(@"", 11.5, UIFontWeightSemibold, kTintBlue);
            _hudPreviewMetaLbl.font = iosMonoDigits(11.5, UIFontWeightSemibold);
            [pvHdr addArrangedSubview:_hudPreviewMetaLbl];
            [pvBox addArrangedSubview:pvHdr];

            _hudPreview = [SDVCustomHudPreviewView new];
            _hudPreview.pcKeysFocusMode = NO;
            _hudPreview.translatesAutoresizingMaskIntoConstraints = NO;
            [_hudPreview.heightAnchor constraintEqualToConstant:88.0].active = YES;
            [_hudPreview updateWithMobileConfig:_mobileCfg];
            [pvBox addArrangedSubview:_hudPreview];
            [hudRows addObject:pvBox];

            [hudRows addObject:[self mkSettingsSwitchRow:SDVL(@"Top Utility Bar", @"Thanh tiện ích trên cùng") icon:@"rectangle.topthird.inset.filled" color:kTintGreen on:_mobileCfg.showTopUtility tag:34 info:SDVL(@"Self-made customizable bar for BAG, MAP, QST, SAVE, KEY, EDIT, and HIDE — completely independent of game UI textures. Tap HIDE to clear all buttons, double-tap anywhere to restore.", @"Thanh nút tự vẽ hoàn toàn độc lập cho BAG · MAP · QST · SAVE · KEY · EDIT · HIDE. Bấm HIDE để ẩn sạch nút, chạm đúp bất kỳ đâu để hiện lại.")]];

            // Pixel vs Smooth Style Switcher
            UIStackView *stRow = mkHStack(8);
            [stRow addArrangedSubview:mkAnimatedIconBadge(@"checkerboard.rectangle", kTintIndigo, 28, SDVIconAnimBreathe)];
            [stRow addArrangedSubview:mkLabel(SDVL(@"UI Style Mode", @"Chế độ giao diện"), 13.5, UIFontWeightMedium, kInkPrimary)];
            [stRow addArrangedSubview:[UIView new]];
            UISegmentedControl *stSeg = [[UISegmentedControl alloc] initWithItems:@[
                SDVL(@"Pixel 16-bit", @"Pixel 16-bit"),
                SDVL(@"Smooth Modern", @"Thường (Mượt)")
            ]];
            stSeg.selectedSegmentIndex = (_mobileCfg.hudStyle == 1) ? 1 : 0;
            [stSeg setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
            [stSeg addTarget:self action:@selector(hudStyleChanged:) forControlEvents:UIControlEventValueChanged];
            [stRow addArrangedSubview:stSeg];
            [hudRows addObject:stRow];

            // 8 Curated Color Swatches + Custom #HEX Button
            [hudRows addObject:[self buildColorSwatchesRowForTarget:0 currentHex:_mobileCfg.hudColorHex]];

            // Opacity, Scale, X, Y Sliders (tags 25..28)
            [hudRows addObject:[self mkSliderRow:SDVL(@"HUD Opacity", @"Độ trong suốt HUD") min:0.15f max:1.00f val:_mobileCfg.hudOpacity valText:[NSString stringWithFormat:@"%d%%", (int)roundf(_mobileCfg.hudOpacity * 100)] tag:25 info:nil icon:@"circle.lefthalf.filled" color:kTintPurple]];
            [hudRows addObject:[self mkSliderRow:SDVL(@"HUD Size", @"Kích cỡ thanh HUD") min:0.65f max:1.50f val:_mobileCfg.hudScale valText:[NSString stringWithFormat:@"%d%%", (int)roundf(_mobileCfg.hudScale * 100)] tag:26 info:SDVL(@"Scales the Top Utility Bar from 65% to 150% while automatically avoiding the Clock.", @"Phóng to/thu nhỏ thanh tiện ích từ 65% đến 150% và tự căn gọn không đè lên đồng hồ.") icon:@"rectangle.resize" color:kTintBlue]];
            [hudRows addObject:[self mkSliderRow:SDVL(@"Position X", @"Vị trí ngang (X)") min:0.01f max:0.85f val:_mobileCfg.topBarX valText:[NSString stringWithFormat:@"%d%%", (int)roundf(_mobileCfg.topBarX * 100)] tag:27 info:nil icon:@"arrow.left.and.right" color:kTintTeal]];
            [hudRows addObject:[self mkSliderRow:SDVL(@"Position Y", @"Vị trí dọc (Y)") min:0.005f max:0.90f val:_mobileCfg.topBarY valText:[NSString stringWithFormat:@"%d%%", (int)roundf(_mobileCfg.topBarY * 100)] tag:28 info:nil icon:@"arrow.up.and.down" color:kTintTeal]];

            // Quick Position Presets + Edit Layout + Reset
            UIStackView *posBtns = mkHStack(6);
            SDVAppleButton *pTL = mkIOSButton(SDVL(@"Top-Left", @"Trái trên"), nil, kBgCardSubtle, kInkPrimary, 11.5, UIEdgeInsetsMake(7, 8, 7, 8));
            pTL.tag = 0; [pTL addTarget:self action:@selector(hudPosPresetTapped:) forControlEvents:UIControlEventTouchUpInside];
            SDVAppleButton *pTC = mkIOSButton(SDVL(@"Top-Center", @"Giữa trên"), nil, kBgCardSubtle, kInkPrimary, 11.5, UIEdgeInsetsMake(7, 8, 7, 8));
            pTC.tag = 1; [pTC addTarget:self action:@selector(hudPosPresetTapped:) forControlEvents:UIControlEventTouchUpInside];
            SDVAppleButton *pBL = mkIOSButton(SDVL(@"Bottom-Left", @"Trái dưới"), nil, kBgCardSubtle, kInkPrimary, 11.5, UIEdgeInsetsMake(7, 8, 7, 8));
            pBL.tag = 2; [pBL addTarget:self action:@selector(hudPosPresetTapped:) forControlEvents:UIControlEventTouchUpInside];
            SDVAppleButton *pEd = mkIOSButton(@"Edit Layout", @"slider.horizontal.below.rectangle", kTintBlue, UIColor.whiteColor, 11.5, UIEdgeInsetsMake(7, 9, 7, 9));
            [pEd addTarget:self action:@selector(enterMobileEditLayoutTapped) forControlEvents:UIControlEventTouchUpInside];
            SDVAppleButton *pRst = mkIOSButton(@"", @"arrow.counterclockwise", [kTintOrange colorWithAlphaComponent:0.14], kTintOrange, 12, UIEdgeInsetsMake(7, 8, 7, 8));
            [pRst setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
            [pRst addTarget:self action:@selector(resetCustomHudTapped) forControlEvents:UIControlEventTouchUpInside];
            [posBtns addArrangedSubview:pTL];
            [posBtns addArrangedSubview:pTC];
            [posBtns addArrangedSubview:pBL];
            [posBtns addArrangedSubview:[UIView new]];
            [posBtns addArrangedSubview:pEd];
            [posBtns addArrangedSubview:pRst];
            [hudRows addObject:posBtns];

            // Per-Button Visibility Chips (BAG, MAP, QST, SAVE, KEY, HIDE, EDIT)
            UIStackView *visBox = mkVStack(6);
            [visBox addArrangedSubview:mkLabel(SDVL(@"Visible Top Bar Buttons (tap to toggle)", @"Chọn nút hiện trên thanh trên (chạm để bật/tắt)"), 12, UIFontWeightMedium, kInkSecondary)];
            UIStackView *chipRow = mkHStack(5);
            chipRow.distribution = UIStackViewDistributionFillEqually;
            NSArray<NSString *> *chipNames = @[@"BAG", @"MAP", @"QST", @"SAVE", @"KEY", @"HIDE", @"EDIT"];
            for (NSInteger bit = 0; bit < (NSInteger)chipNames.count; bit++) {
                BOOL on = ((_mobileCfg.hudMask >> bit) & 1) != 0;
                SDVAppleButton *cb = mkIOSButton(chipNames[bit], nil,
                    on ? [kTintGreen colorWithAlphaComponent:0.18] : kBgCardSubtle,
                    on ? kTintGreen : kInkTertiary, 11.0, UIEdgeInsetsMake(6, 2, 6, 2));
                cb.layer.cornerRadius = 7.5;
                cb.layer.borderWidth = on ? 1.0 : 0.0;
                cb.layer.borderColor = on ? [kTintGreen colorWithAlphaComponent:0.45].CGColor : UIColor.clearColor.CGColor;
                cb.tag = 7100 + bit;
                [cb addTarget:self action:@selector(hudButtonChipTapped:) forControlEvents:UIControlEventTouchUpInside];
                [chipRow addArrangedSubview:cb];
            }
            [visBox addArrangedSubview:chipRow];
            [hudRows addObject:visBox];

            [hudRows addObject:[self mkSettingsSwitchRow:SDVL(@"Emote Button", @"Nút biểu cảm (Emote)") icon:@"face.smiling.fill" color:kTintOrange on:_mobileCfg.showEmoteButton tag:40 info:SDVL(@"Shows a quick button to open the character emote wheel.", @"Hiện nút nhỏ mở nhanh bảng biểu cảm nhân vật.")]];
            [hudRows addObject:[self mkSettingsSwitchRow:SDVL(@"Tool Hit Location Box", @"Ô đỏ chỉ mục tiêu công cụ") icon:@"viewfinder" color:kTintRed on:_mobileCfg.showToolHitLocation tag:53 info:SDVL(@"Highlights the exact ground tile your active tool will hit.", @"Hiển thị ô vuông đỏ đánh dấu chính xác ô đất công cụ sẽ tác động.")]];

            [_pane addArrangedSubview:mkGroupedRows(hudRows, 14)];
            [self updateCustomHudPreviewMeta];
        }

        [_pane addArrangedSubview:mkSectionTitle(SDVL(@"Menus & Input", @"Thao tác Menu & Nhập liệu"))];
        [_pane addArrangedSubview:mkGroupedRows(@[
            [self mkSettingsSwitchRow:SDVL(@"Mobile Shop & Drag-Drop", @"Shop & Kéo-Thả kiểu Mobile") icon:@"cart.fill" color:kTintGreen on:_mobileCfg.mobileShopAndDrag tag:36 info:SDVL(@"Enables 1:1 shop scrolling, 1..999 quantity slider, smooth drag-and-drop in inventory/chests, and easy bait/tackle attachment.", @"Bật cuộn Shop 1:1, thanh số lượng 1..999, kéo thả mượt giữa Balô/Rương và gắn mồi/phao nhanh.")],
            [self mkSettingsSwitchRow:SDVL(@"Mobile Crafting Panel", @"Chế tạo kiểu Mobile") icon:@"wrench.and.screwdriver.fill" color:kTintOrange on:_mobileCfg.safeCrafting tag:38 info:SDVL(@"Tap any recipe once to preview ingredients and pick quantity before crafting.", @"Chạm 1 lần vào công thức để xem nguyên liệu và chọn số lượng chế tạo an toàn.")],
            [self mkSettingsSwitchRow:SDVL(@"Safe Dialogue & Tooltips", @"Hội thoại 2 chạm & Mô tả cố định") icon:@"text.bubble.fill" color:kTintTeal on:_mobileCfg.safeDialogueAndTooltip tag:47 info:SDVL(@"Pins item tooltips cleanly and requires a confirming second tap on dialogue choices so you never misclick.", @"Cố định khung mô tả vật phẩm và chọn hội thoại 2 chạm chống bấm nhầm câu trả lời.")],
            [self mkSettingsSwitchRow:SDVL(@"Auto iOS Keyboard", @"Tự bật bàn phím iOS") icon:@"keyboard.chevron.compact.down" color:kTintTeal on:_mobileCfg.autoKeyboard tag:37 info:SDVL(@"Automatically pops up the native iOS keyboard whenever a text input box is tapped.", @"Tự động bật bàn phím iOS gốc mỗi khi chạm vào ô đặt tên hoặc tìm kiếm.")]
        ], 48)];

        [_pane addArrangedSubview:mkSectionTitle(SDVL(@"Display & Safe Area", @"Hiển thị & Vùng an toàn"))];
        NSString *uiScTxt = (_mobileCfg.uiScaleOverride >= 0.73f)
            ? [NSString stringWithFormat:@"%d%%", (int)roundf(_mobileCfg.uiScaleOverride * 100)]
            : SDVL(@"Default", @"Mặc định");
        float uiScVal = (_mobileCfg.uiScaleOverride >= 0.73f) ? _mobileCfg.uiScaleOverride : 0.70f;
        NSString *safePadTxt = (_mobileCfg.safePaddingPx < 0)
            ? SDVL(@"Auto", @"Tự động")
            : [NSString stringWithFormat:@"%ld px", (long)_mobileCfg.safePaddingPx];
        float safePadVal = (_mobileCfg.safePaddingPx < 0) ? -4.0f : (float)_mobileCfg.safePaddingPx;
        [_pane addArrangedSubview:mkGroupedRows(@[
            [self mkSliderRow:SDVL(@"Dynamic Island / Notch Padding", @"Đệm lề Tai thỏ / Dynamic Island") min:-4.0f max:80.0f val:safePadVal valText:safePadTxt tag:19 info:SDVL(@"Extra horizontal inset so HUD elements stay clear of the Dynamic Island or notch.", @"Khoảng đệm ngang đẩy giao diện tránh khu vực Tai thỏ / Dynamic Island.") icon:@"iphone.gen3" color:kTintIndigo],
            [self mkSliderRow:SDVL(@"Game & Mod UI Scale", @"Tỉ lệ giao diện Game & Mod") min:0.70f max:2.00f val:uiScVal valText:uiScTxt tag:18 info:SDVL(@"Enlarges Stardew Valley's HUD, clock, toolbar, and dialogue boxes up to 200%. Tall PC and Mod menus (Inventory, Shop, CJB, GMCM) automatically auto-fit to your screen height so close (X) buttons and bottom rows never clip off-screen.", @"Phóng to HUD, đồng hồ, thanh công cụ và hộp thoại Stardew Valley lên tới 200%. Các cửa sổ Menu PC & Mod cao (Túi đồ, Shop, CJB, GMCM) sẽ tự động co vừa chiều cao màn hình để không bao giờ bị cắt mất nút đóng (X) hay hàng dưới cùng.") icon:@"textformat.size" color:kTintBlue]
        ], 14)];

    } else if (_ctrlSectionTab == 2) {
        // ==================== SUBTAB 2: PC HOTKEYS ====================
        NSArray<NSDictionary *> *detectedModKeys = [self detectInstalledModHotkeys];
        if (detectedModKeys.count > 0) {
            [_pane addArrangedSubview:mkSectionTitle(SDVL(@"Detected Mod Hotkeys", @"Phím tắt Mod tự nhận diện"))];
            UIStackView *smBox = mkVStack(8);
            UIStackView *smHdr = mkHStack(10);
            [smHdr addArrangedSubview:mkAnimatedIconBadge(@"wand.and.stars", kTintGreen, 30, SDVIconAnimSparkle)];
            UIStackView *smTxt = mkVStack(1.5);
            [smTxt addArrangedSubview:mkLabel([NSString stringWithFormat:SDVL(@"Found %lu mod hotkeys", @"Phát hiện %lu phím tắt Mod"), (unsigned long)detectedModKeys.count], 14, UIFontWeightSemibold, kInkPrimary)];
            NSMutableArray<NSString *> *summaryParts = [NSMutableArray array];
            NSUInteger missingCnt = 0;
            for (NSDictionary *mk in detectedModKeys) {
                BOOL exists = [mk[@"alreadyBound"] boolValue];
                if (!exists) missingCnt++;
                [summaryParts addObject:[NSString stringWithFormat:@"%@ [%@%@]", mk[@"modName"], mk[@"label"], exists ? @" ✓" : @""]];
            }
            [smTxt addArrangedSubview:mkLabel([summaryParts componentsJoinedByString:@" · "], 12, UIFontWeightRegular, kInkSecondary)];
            [smHdr addArrangedSubview:smTxt];
            [smBox addArrangedSubview:smHdr];

            if (missingCnt > 0) {
                SDVAppleButton *autoBtn = mkIOSButton([NSString stringWithFormat:SDVL(@"Auto-Bind %lu Missing Keys", @"Tự gắn %lu phím còn thiếu"), (unsigned long)missingCnt], @"bolt.badge.checkmark.fill", kTintGreen, UIColor.whiteColor, 13, UIEdgeInsetsMake(9, 12, 9, 12));
                [autoBtn addTarget:self action:@selector(autoBindModHotkeysTapped) forControlEvents:UIControlEventTouchUpInside];
                [smBox addArrangedSubview:autoBtn];
            } else {
                [smBox addArrangedSubview:mkLabel(SDVL(@"✓ All detected mod hotkeys are already bound.", @"✓ Tất cả phím tắt Mod đã được gắn sẵn."), 12, UIFontWeightSemibold, kTintGreen)];
            }
            [_pane addArrangedSubview:mkGroupedCard(smBox, UIEdgeInsetsMake(11, 14, 11, 14))];
        }

        [_pane addArrangedSubview:mkSectionTitle(SDVL(@"PC Keys Appearance (Self-Made UI)", @"Giao diện Phím PC (UI Tự Làm)"))];
        {
            NSMutableArray<UIView *> *pcStyleRows = [NSMutableArray array];

            UIStackView *pvBox = mkVStack(6);
            UIStackView *pvHdr = mkHStack(6);
            [pvHdr addArrangedSubview:mkAnimatedIconBadge(@"paintpalette.fill", kTintPurple, 26, SDVIconAnimWiggle)];
            [pvHdr addArrangedSubview:mkLabel(SDVL(@"Live PC Key Preview", @"Xem trước phím PC"), 13.5, UIFontWeightSemibold, kInkPrimary)];
            [pvHdr addArrangedSubview:[UIView new]];
            _hudPreviewMetaLbl = mkLabel(@"", 11.5, UIFontWeightSemibold, kTintPurple);
            _hudPreviewMetaLbl.font = iosMonoDigits(11.5, UIFontWeightSemibold);
            [pvHdr addArrangedSubview:_hudPreviewMetaLbl];
            [pvBox addArrangedSubview:pvHdr];

            _hudPreview = [SDVCustomHudPreviewView new];
            _hudPreview.pcKeysFocusMode = YES;
            _hudPreview.translatesAutoresizingMaskIntoConstraints = NO;
            [_hudPreview.heightAnchor constraintEqualToConstant:72.0].active = YES;
            [_hudPreview updateWithMobileConfig:_mobileCfg];
            [pvBox addArrangedSubview:_hudPreview];
            [pcStyleRows addObject:pvBox];

            [pcStyleRows addObject:[self mkSettingsSwitchRow:SDVL(@"Sync Style & Color with Top HUD", @"Đồng bộ kiểu & màu với Thanh trên") icon:@"link" color:kTintBlue on:_mobileCfg.pcKeySyncHud tag:56 info:SDVL(@"When enabled, PC keys automatically match your Top Utility Bar's style, color, and opacity. Turn off to customize PC keys independently.", @"Khi bật, các nút phím PC tự đồng bộ kiểu Pixel/Thường, màu sắc và độ mờ với Thanh tiện ích trên. Tắt để tùy chỉnh riêng cho phím PC.")]];

            if (!_mobileCfg.pcKeySyncHud) {
                UIStackView *psRow = mkHStack(8);
                [psRow addArrangedSubview:mkAnimatedIconBadge(@"checkerboard.rectangle", kTintPurple, 28, SDVIconAnimBreathe)];
                [psRow addArrangedSubview:mkLabel(SDVL(@"PC Key Style", @"Chế độ phím PC"), 13.5, UIFontWeightMedium, kInkPrimary)];
                [psRow addArrangedSubview:[UIView new]];
                UISegmentedControl *psSeg = [[UISegmentedControl alloc] initWithItems:@[
                    SDVL(@"Pixel 16-bit", @"Pixel 16-bit"),
                    SDVL(@"Smooth Modern", @"Thường (Mượt)")
                ]];
                psSeg.selectedSegmentIndex = (_mobileCfg.pcKeyStyle == 1) ? 1 : 0;
                [psSeg setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
                [psSeg addTarget:self action:@selector(pcKeyStyleChanged:) forControlEvents:UIControlEventValueChanged];
                [psRow addArrangedSubview:psSeg];
                [pcStyleRows addObject:psRow];

                [pcStyleRows addObject:[self buildColorSwatchesRowForTarget:1 currentHex:_mobileCfg.pcKeyColorHex]];
                [pcStyleRows addObject:[self mkSliderRow:SDVL(@"PC Key Opacity", @"Độ trong suốt phím PC") min:0.15f max:1.00f val:_mobileCfg.pcKeyOpacity valText:[NSString stringWithFormat:@"%d%%", (int)roundf(_mobileCfg.pcKeyOpacity * 100)] tag:29 info:nil icon:@"circle.lefthalf.filled" color:kTintPurple]];
            }

            [pcStyleRows addObject:[self mkSliderRow:SDVL(@"PC Key Size Scale", @"Kích cỡ phím PC") min:0.65f max:1.50f val:_mobileCfg.pcKeyScale valText:[NSString stringWithFormat:@"%d%%", (int)roundf(_mobileCfg.pcKeyScale * 100)] tag:30 info:SDVL(@"Uniformly scales all on-screen PC keys (you can still resize individual keys in Edit Layout).", @"Phóng to/thu nhỏ đồng loạt toàn bộ nút PC (vẫn có thể kéo góc + chỉnh riêng từng nút trong Edit Layout).") icon:@"rectangle.resize" color:kTintIndigo]];
            [_pane addArrangedSubview:mkGroupedRows(pcStyleRows, 14)];
            [self updateCustomHudPreviewMeta];
        }

        [_pane addArrangedSubview:mkSectionTitle(SDVL(@"Custom On-Screen PC Keys", @"Nút phím máy tính tùy chọn"))];
        {
            NSMutableArray<UIView *> *ckRows = [NSMutableArray array];
            UIStackView *addRow = mkHStack(8);
            [addRow addArrangedSubview:mkAnimatedIconBadge(@"keyboard.fill", kTintPurple, 28, SDVIconAnimBreathe)];
            [addRow addArrangedSubview:mkLabel([NSString stringWithFormat:SDVL(@"On-Screen Keys (%lu/16)", @"Phím trên màn hình (%lu/16)"), (unsigned long)_mobileCfg.customKeys.count], 13.5, UIFontWeightSemibold, kInkPrimary)];
            [addRow addArrangedSubview:mkFeatureInfoButton(
                SDVL(@"Custom PC Keys", @"Phím tắt PC trên màn hình"),
                SDVL(@"Tap any key below (purple row = most popular mod hotkeys) to add a floating touch button, then tap Edit Layout to position or resize it.",
                     @"Chạm phím bên dưới (hàng tím là các phím Mod hay dùng nhất) để thêm nút nổi lên màn hình, sau đó bấm Edit Layout để kéo vị trí & kích thước."),
                @"keyboard.fill", kTintPurple)];
            [addRow addArrangedSubview:[UIView new]];
            SDVAppleButton *editBtn = mkIOSButton(@"Edit Layout", @"slider.horizontal.below.rectangle", kTintBlue, UIColor.whiteColor, 12.5, UIEdgeInsetsMake(7, 11, 7, 11));
            [editBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
            [editBtn addTarget:self action:@selector(enterMobileEditLayoutTapped) forControlEvents:UIControlEventTouchUpInside];
            [addRow addArrangedSubview:editBtn];
            [ckRows addObject:addRow];

            static NSArray<NSDictionary *> *kAllPcKeys = nil;
            if (!kAllPcKeys) {
                kAllPcKeys = @[
                    @{@"l": @"P",    @"k": @80},  @{@"l": @"I",    @"k": @73},  @{@"l": @"F1",   @"k": @112}, @{@"l": @"TAB",  @"k": @9},
                    @{@"l": @"ESC",  @"k": @27},  @{@"l": @"SHFT", @"k": @160}, @{@"l": @"CTRL", @"k": @162}, @{@"l": @"ALT",  @"k": @164},
                    @{@"l": @"SPC",  @"k": @32},  @{@"l": @"ENT",  @"k": @13},  @{@"l": @"T",    @"k": @84},  @{@"l": @"Y",    @"k": @89},
                    @{@"l": @"F2",   @"k": @113}, @{@"l": @"F3",   @"k": @114}, @{@"l": @"F4",   @"k": @115}, @{@"l": @"F5",   @"k": @116},
                    @{@"l": @"F6",   @"k": @117}, @{@"l": @"F7",   @"k": @118}, @{@"l": @"F8",   @"k": @119}, @{@"l": @"F9",   @"k": @120},
                    @{@"l": @"F10",  @"k": @121}, @{@"l": @"F11",  @"k": @122}, @{@"l": @"F12",  @"k": @123}, @{@"l": @"BCK",  @"k": @8},
                    @{@"l": @"A",    @"k": @65},  @{@"l": @"B",    @"k": @66},  @{@"l": @"C",    @"k": @67},  @{@"l": @"D",    @"k": @68},
                    @{@"l": @"E",    @"k": @69},  @{@"l": @"F",    @"k": @70},  @{@"l": @"G",    @"k": @71},  @{@"l": @"H",    @"k": @72},
                    @{@"l": @"J",    @"k": @74},  @{@"l": @"K",    @"k": @75},  @{@"l": @"L",    @"k": @76},  @{@"l": @"M",    @"k": @77},
                    @{@"l": @"N",    @"k": @78},  @{@"l": @"O",    @"k": @79},  @{@"l": @"Q",    @"k": @81},  @{@"l": @"R",    @"k": @82},
                    @{@"l": @"S",    @"k": @83},  @{@"l": @"U",    @"k": @85},  @{@"l": @"V",    @"k": @86},  @{@"l": @"W",    @"k": @87},
                    @{@"l": @"X",    @"k": @88},  @{@"l": @"Z",    @"k": @90},  @{@"l": @"1",    @"k": @49},  @{@"l": @"2",    @"k": @50},
                    @{@"l": @"3",    @"k": @51},  @{@"l": @"4",    @"k": @52},  @{@"l": @"5",    @"k": @53},  @{@"l": @"6",    @"k": @54},
                    @{@"l": @"7",    @"k": @55},  @{@"l": @"8",    @"k": @56},  @{@"l": @"9",    @"k": @57},  @{@"l": @"0",    @"k": @48},
                    @{@"l": @"-",    @"k": @189}, @{@"l": @"+",    @"k": @187}, @{@"l": @"[",    @"k": @219}, @{@"l": @"]",    @"k": @221},
                    @{@"l": @"~",    @"k": @192}, @{@"l": @"UP",   @"k": @38},  @{@"l": @"DN",   @"k": @40},  @{@"l": @"LT",   @"k": @37},
                    @{@"l": @"RT",   @"k": @39}
                ];
            }
            UIStackView *gridBox = mkVStack(5);
            NSInteger cols = 8;
            NSInteger total = (NSInteger)kAllPcKeys.count;
            for (NSInteger r = 0; r < (total + cols - 1) / cols; r++) {
                UIStackView *gRow = mkHStack(5);
                gRow.distribution = UIStackViewDistributionFillEqually;
                for (NSInteger c = 0; c < cols; c++) {
                    NSInteger idx = r * cols + c;
                    if (idx < total) {
                        NSDictionary *kd = kAllPcKeys[idx];
                        BOOL isHot = (idx < 12);
                        UIColor *bg = isHot ? [kTintPurple colorWithAlphaComponent:0.16] : kBgCardSubtle;
                        UIColor *fg = isHot ? kTintPurple : kInkPrimary;
                        SDVAppleButton *kb = mkIOSButton(kd[@"l"], nil, bg, fg, 12, UIEdgeInsetsMake(7, 2, 7, 2));
                        kb.layer.cornerRadius = 7.5;
                        kb.tag = 6000 + [kd[@"k"] integerValue];
                        kb.accessibilityValue = kd[@"l"];
                        [kb addTarget:self action:@selector(pcKeyGridButtonTapped:) forControlEvents:UIControlEventTouchUpInside];
                        [gRow addArrangedSubview:kb];
                    } else {
                        [gRow addArrangedSubview:[UIView new]];
                    }
                }
                [gridBox addArrangedSubview:gRow];
            }
            [ckRows addObject:gridBox];
            [_pane addArrangedSubview:mkGroupedRows(ckRows, 14)];

            if (_mobileCfg.customKeys.count > 0) {
                [_pane addArrangedSubview:mkSectionTitle(SDVL(@"Active Keys", @"Phím đang hiển thị"))];
                NSMutableArray<UIView *> *activeKeys = [NSMutableArray array];
                for (SDVCustomKeyEntry *ce in _mobileCfg.customKeys) {
                    UIStackView *kr = mkHStack(10);
                    [kr addArrangedSubview:mkBadgePill(ce.label ?: @"KEY", [kTintPurple colorWithAlphaComponent:0.16], kTintPurple, 12)];
                    UIStackView *kt = mkVStack(1);
                    [kt addArrangedSubview:mkLabel([NSString stringWithFormat:@"%@ (Key %ld)", ce.label, (long)ce.keyCode], 13, UIFontWeightSemibold, kInkPrimary)];
                    [kt addArrangedSubview:mkLabel([NSString stringWithFormat:@"%.0f%%, %.0f%% · %.0f%% × %.0f%%", ce.x * 100, ce.y * 100, ce.w * 100, ce.h * 100], 11.5, UIFontWeightRegular, kInkSecondary)];
                    [kr addArrangedSubview:kt];
                    [kr addArrangedSubview:[UIView new]];
                    SDVAppleButton *delBtn = mkIOSButton(@"", @"trash", [kTintRed colorWithAlphaComponent:0.14], kTintRed, 12, UIEdgeInsetsMake(6, 9, 6, 9));
                    delBtn.tag = 5000 + ce.keyId;
                    [delBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
                    [delBtn addTarget:self action:@selector(deleteCustomPcKeyTapped:) forControlEvents:UIControlEventTouchUpInside];
                    [kr addArrangedSubview:delBtn];
                    [activeKeys addObject:kr];
                }
                [_pane addArrangedSubview:mkGroupedRows(activeKeys, 46)];
            }
        }
    } else {
        // ==================== SUBTAB 3: ENGINE, RAM, FPS, AUDIO & LANGUAGE ====================
        [_pane addArrangedSubview:mkSectionTitle(SDVL(@"Memory & 4-Layer RAM Shield", @"Bộ nhớ RAM & Tối ưu 4 lớp"))];

        UIStackView *ramRow = mkVStack(7);
        UIStackView *ramHdr = mkHStack(6);
        [ramHdr addArrangedSubview:mkAnimatedIconBadge(@"memorychip.fill", kTintPurple, 28, SDVIconAnimPulse)];
        [ramHdr addArrangedSubview:mkLabel(SDVL(@"RAM Usage", @"Bộ nhớ RAM"), 14, UIFontWeightSemibold, kInkPrimary)];
        [ramHdr addArrangedSubview:mkFeatureInfoButton(
            SDVL(@"4-Layer RAM Optimizer", @"Tối ưu RAM 4 lớp"),
            SDVL(@"Monitors live iOS Jetsam headroom, evicts unused map tilesheets & VRAM between warps, and triggers compacting GC before memory spikes.",
                 @"Theo dõi trực tiếp giới hạn Jetsam iOS, tự giải phóng VRAM/tilesheet map cũ khi chuyển khu vực và dọn nén bộ nhớ trước khi tràn RAM."),
            @"memorychip.fill", kTintPurple)];
        [ramHdr addArrangedSubview:[UIView new]];
        _ramHeadlineLbl = mkLabel(@"-- MB", 13.5, UIFontWeightSemibold, kTintGreen);
        _ramHeadlineLbl.font = iosMonoDigits(13.5, UIFontWeightSemibold);
        [ramHdr addArrangedSubview:_ramHeadlineLbl];
        [ramRow addArrangedSubview:ramHdr];

        _ramBarTrack = [UIView new];
        _ramBarTrack.backgroundColor = kBgCardSubtle;
        _ramBarTrack.layer.cornerRadius = 4.0;
        _ramBarTrack.clipsToBounds = YES;
        [_ramBarTrack.heightAnchor constraintEqualToConstant:8].active = YES;

        _ramBarFill = [UIView new];
        _ramBarFill.backgroundColor = kTintGreen;
        _ramBarFill.layer.cornerRadius = 4.0;
        _ramBarFill.translatesAutoresizingMaskIntoConstraints = NO;
        [_ramBarTrack addSubview:_ramBarFill];
        _ramBarFillW = [_ramBarFill.widthAnchor constraintEqualToConstant:40];
        [NSLayoutConstraint activateConstraints:@[
            [_ramBarFill.leadingAnchor constraintEqualToAnchor:_ramBarTrack.leadingAnchor],
            [_ramBarFill.topAnchor constraintEqualToAnchor:_ramBarTrack.topAnchor],
            [_ramBarFill.bottomAnchor constraintEqualToAnchor:_ramBarTrack.bottomAnchor],
            _ramBarFillW
        ]];
        [ramRow addArrangedSubview:_ramBarTrack];

        _ramDetailLbl = mkLabel(SDVL(@"Sampling memory…", @"Đang đọc bộ nhớ…"), 12, UIFontWeightRegular, kInkSecondary);
        _ramDetailLbl.font = iosMonoDigits(12, UIFontWeightRegular);
        [ramRow addArrangedSubview:_ramDetailLbl];

        UIView *alertSwRow = [self mkSettingsSwitchRow:SDVL(@"RAM Save Warning (85% / 90%)", @"Cảnh báo lưu khi RAM 85% / 90%") icon:@"exclamationmark.shield.fill" color:kTintRed on:SDVRamMonitor.shared.ramAlertEnabled tag:22 info:SDVL(@"Displays a non-intrusive warning banner when RAM approaches the iOS Jetsam limit so you can sleep or QuickSave safely.", @"Hiện cảnh báo nổi khi RAM tiệm cận giới hạn iOS Jetsam để bạn kịp lưu game an toàn.")];
        UIView *hudSwRow = [self mkSettingsSwitchRow:SDVL(@"Floating RAM & FPS HUD", @"Thanh đo RAM & FPS nổi") icon:@"gauge.medium" color:kTintGreen on:SDVRamMonitor.shared.hudEnabled tag:20 info:SDVL(@"Shows a compact draggable live RAM & FPS counter on screen during gameplay.", @"Hiện thanh nổi theo dõi RAM & FPS trực tiếp trên màn hình (có thể kéo di chuyển). ")];
        UIView *logSwRow = [self mkSettingsSwitchRow:SDVL(@"Trim Verbose TRACE Logs", @"Lọc bớt log TRACE thừa") icon:@"doc.text.magnifyingglass" color:kTintOrange on:[SDVRamMonitor.shared trimLogsEnabledForDocs:_root.path] tag:21 info:SDVL(@"Reduces noisy TRACE disk writes in engine-latest.log for lower I/O and faster gameplay.", @"Bỏ bớt dòng TRACE thừa khi ghi engine-latest.log giúp giảm ghi ổ đĩa và mượt hơn.")];

        UIStackView *ramBtns = mkHStack(8);
        SDVAppleButton *gcBtn = mkIOSButton(SDVL(@"Clean RAM", @"Dọn RAM ngay"), @"sparkles", [kTintBlue colorWithAlphaComponent:0.14], kTintBlue, 13, UIEdgeInsetsMake(8, 12, 8, 12));
        [gcBtn addTarget:self action:@selector(forceGcNowTapped) forControlEvents:UIControlEventTouchUpInside];
        SDVAppleButton *rstPeak = mkIOSButton(SDVL(@"Reset Peak", @"Đặt lại Peak"), @"arrow.counterclockwise", kBgCardSubtle, kInkPrimary, 12.5, UIEdgeInsetsMake(8, 10, 8, 10));
        [rstPeak addTarget:self action:@selector(resetRamPeakTapped) forControlEvents:UIControlEventTouchUpInside];
        SDVAppleButton *rstPos = mkIOSButton(SDVL(@"Center HUD", @"Về góc trên"), @"arrow.up.to.line", kBgCardSubtle, kInkPrimary, 12.5, UIEdgeInsetsMake(8, 10, 8, 10));
        [rstPos addTarget:self action:@selector(resetRamHudPosTapped) forControlEvents:UIControlEventTouchUpInside];
        [ramBtns addArrangedSubview:gcBtn];
        [ramBtns addArrangedSubview:rstPeak];
        [ramBtns addArrangedSubview:rstPos];
        [ramBtns addArrangedSubview:[UIView new]];

        [_pane addArrangedSubview:mkGroupedRows(@[ramRow, alertSwRow, hudSwRow, logSwRow, ramBtns], 52)];
        [self refreshRamCardNow];
        __weak typeof(self) weakSelf = self;
        _ramUiTimer = [NSTimer scheduledTimerWithTimeInterval:1.0 repeats:YES block:^(NSTimer *t) {
            (void)t;
            [weakSelf refreshRamCardNow];
        }];

        // Card 2: Performance & Visuals
        [_pane addArrangedSubview:mkSectionTitle(SDVL(@"Performance & Visuals", @"Hiệu năng & Đồ họa"))];
        UIStackView *fpsRow = mkVStack(6);
        UIStackView *fpsTop = mkHStack(8);
        [fpsTop addArrangedSubview:mkAnimatedIconBadge(@"battery.75", kTintGreen, 28, SDVIconAnimSweep)];
        [fpsTop addArrangedSubview:mkLabel(SDVL(@"Frame Rate Limit", @"Giới hạn FPS (Pin / Nhiệt)"), 13.5, UIFontWeightRegular, kInkPrimary)];
        [fpsTop addArrangedSubview:mkFeatureInfoButton(
            SDVL(@"Battery Saver FPS Limit", @"Giới hạn FPS tiết kiệm pin"),
            SDVL(@"Caps rendering to 45 or 30 FPS to keep your device cool while keeping simulation at full 60Hz — automatically boosts to 60 FPS during fishing and minigames.",
                 @"Giới hạn khung hình 45 hoặc 30 FPS giúp máy mát và bền pin hơn trong khi logic game vẫn 60Hz — tự tăng lên 60 FPS khi câu cá hoặc chơi minigame."),
            @"battery.75", kTintGreen)];
        [fpsTop addArrangedSubview:[UIView new]];
        [fpsRow addArrangedSubview:fpsTop];
        UISegmentedControl *fpsSeg = [[UISegmentedControl alloc] initWithItems:@[@"60 FPS", @"45 FPS", @"30 FPS"]];
        NSInteger fpsIdx = (_mobileCfg.batterySaverFpsMode == 2) ? 1 : ((_mobileCfg.batterySaverFpsMode == 1) ? 2 : 0);
        fpsSeg.selectedSegmentIndex = fpsIdx;
        [fpsSeg addTarget:self action:@selector(batterySaverFpsChanged:) forControlEvents:UIControlEventValueChanged];
        [fpsRow addArrangedSubview:fpsSeg];

        UIStackView *menuFpsRow = mkVStack(6);
        UIStackView *menuFpsTop = mkHStack(8);
        [menuFpsTop addArrangedSubview:mkAnimatedIconBadge(@"speedometer", kTintBlue, 28, SDVIconAnimSweep)];
        [menuFpsTop addArrangedSubview:mkLabel(SDVL(@"In-Game Menu FPS", @"FPS trong Menu game"), 13.5, UIFontWeightRegular, kInkPrimary)];
        [menuFpsTop addArrangedSubview:mkFeatureInfoButton(
            SDVL(@"In-Game Menu FPS", @"FPS trong Balô, Rương & Shop"),
            SDVL(@"Choose 60 FPS for buttery drag-and-drop & scrolling inside inventory, chests, and shops, or 30 FPS to save battery.",
                 @"Chọn 60 FPS để kéo thả Balô và cuộn Shop siêu mượt, hoặc 30 FPS để tiết kiệm pin hơn."),
            @"speedometer", kTintBlue)];
        [menuFpsTop addArrangedSubview:[UIView new]];
        [menuFpsRow addArrangedSubview:menuFpsTop];
        UISegmentedControl *menuFpsSeg = [[UISegmentedControl alloc] initWithItems:@[SDVL(@"60 FPS (Smooth)", @"60 FPS (Mượt)"), SDVL(@"30 FPS (Eco)", @"30 FPS (Tiết kiệm)")]];
        menuFpsSeg.selectedSegmentIndex = _mobileCfg.menuFps30 ? 1 : 0;
        [menuFpsSeg addTarget:self action:@selector(menuFpsChanged:) forControlEvents:UIControlEventValueChanged];
        [menuFpsRow addArrangedSubview:menuFpsSeg];

        [_pane addArrangedSubview:mkGroupedRows(@[
            [self mkSettingsSwitchRow:SDVL(@"Reduce Weather Particles", @"Giảm hạt thời tiết thừa") icon:@"cloud.rain.fill" color:kTintTeal on:_mobileCfg.reduceWeather tag:39 info:SDVL(@"Thins out heavy rain/snow/petal particles to keep frame rates steady during storms.", @"Giảm mật độ hạt mưa/tuyết/cánh hoa thừa giúp giữ FPS ổn định khi mưa bão.")],
            fpsRow,
            menuFpsRow,
            [self mkSettingsSwitchRow:SDVL(@"Aurora Backdrop", @"Nền động Cực Quang (Aurora)") icon:@"sparkles" color:kTintPurple on:_mobileCfg.auroraBackdrop tag:55 info:SDVL(@"Toggles the live GPU Aurora background inside Mod Garden.", @"Bật hoặc tắt hiệu ứng nền động Cực Quang (Aurora) bên trong Mod Garden.")]
        ], 48)];

        // Card 3: System, Audio & Language
        [_pane addArrangedSubview:mkSectionTitle(SDVL(@"System, Audio & Language", @"Hệ thống, Âm thanh & Ngôn ngữ"))];

        UIStackView *langRow = mkHStack(8);
        [langRow addArrangedSubview:mkAnimatedIconBadge(@"globe", kTintBlue, 28, SDVIconAnimPulse)];
        [langRow addArrangedSubview:mkLabel(SDVL(@"Language", @"Ngôn ngữ"), 13.5, UIFontWeightRegular, kInkPrimary)];
        [langRow addArrangedSubview:[UIView new]];
        UISegmentedControl *langSeg = [[UISegmentedControl alloc] initWithItems:@[@"English", @"Tiếng Việt"]];
        langSeg.selectedSegmentIndex = sdvIsVietnamese() ? 1 : 0;
        [langSeg setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
        [langSeg addTarget:self action:@selector(languageSegChanged:) forControlEvents:UIControlEventValueChanged];
        [langRow addArrangedSubview:langSeg];

        UIStackView *asRow = mkVStack(6);
        UIStackView *asTop = mkHStack(8);
        [asTop addArrangedSubview:mkAnimatedIconBadge(@"clock.arrow.circlepath", kTintTeal, 28, SDVIconAnimSweep)];
        [asTop addArrangedSubview:mkLabel(SDVL(@"Auto-Save ([AUTO] Slot)", @"Tự động lưu ([AUTO])"), 13.5, UIFontWeightRegular, kInkPrimary)];
        [asTop addArrangedSubview:mkFeatureInfoButton(
            SDVL(@"Periodic Auto-Save", @"Tự động lưu định kỳ"),
            SDVL(@"Saves safely to the [AUTO] QuickSave slot only while standing idle outside mines/caves so combat never stutters.",
                 @"Tự động lưu vào ô [AUTO] chỉ khi đứng yên ngoài hầm mỏ/hang động để không bao giờ khựng lúc chiến đấu."),
            @"clock.arrow.circlepath", kTintTeal)];
        [asTop addArrangedSubview:[UIView new]];
        [asRow addArrangedSubview:asTop];
        UISegmentedControl *asSeg = [[UISegmentedControl alloc] initWithItems:@[
            SDVL(@"Off", @"Tắt"),
            SDVL(@"3 min", @"3 phút"),
            SDVL(@"5 min", @"5 phút"),
            SDVL(@"10 min", @"10 phút")
        ]];
        NSInteger asIdx = 0;
        if (_mobileCfg.autoSaveMinutes == 3) asIdx = 1;
        else if (_mobileCfg.autoSaveMinutes == 5) asIdx = 2;
        else if (_mobileCfg.autoSaveMinutes == 10) asIdx = 3;
        asSeg.selectedSegmentIndex = asIdx;
        [asSeg addTarget:self action:@selector(autoSaveMinutesChanged:) forControlEvents:UIControlEventValueChanged];
        [asRow addArrangedSubview:asSeg];

        [_pane addArrangedSubview:mkGroupedRows(@[
            langRow,
            asRow,
            [self mkSettingsSwitchRow:SDVL(@"Auto-Pause on Background", @"Tự tạm dừng khi chuyển app") icon:@"pause.circle.fill" color:kTintIndigo on:_mobileCfg.autoPauseOnBackground tag:45 info:SDVL(@"Automatically pauses single-player time when switching apps or pulling down Notification Center.", @"Tự tạm dừng thời gian khi vuốt thanh Thông báo hoặc chuyển sang ứng dụng khác (Chơi đơn).")],
            [self mkSettingsSwitchRow:SDVL(@"Fishing Bite Haptics", @"Rung Haptic khi cá cắn câu") icon:@"waveform.path" color:kTintBlue on:_mobileCfg.fishingHaptic tag:46 info:SDVL(@"Triggers a crisp haptic pulse the instant a fish bites your bobber.", @"Rung phản hồi nhẹ tức thì ngay khi cá cắn phao câu.")],
            [self mkSettingsSwitchRow:SDVL(@"Respect Mute Switch", @"Tôn trọng nút gạt im lặng") icon:@"bell.slash.fill" color:kTintOrange on:_mobileCfg.respectMuteSwitch tag:52 info:SDVL(@"Silences game audio when your iPhone's hardware Silent switch is toggled on.", @"Tự động tắt tiếng game khi bạn gạt nút im lặng trên thân iPhone.")]
        ], 48)];
    }
}

-(void)ctrlSectionChanged:(UISegmentedControl *)seg {
    _ctrlSectionTab = seg.selectedSegmentIndex;
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    [self renderAll:NO];
}

-(void)uiSubTabChanged:(UISegmentedControl *)seg {
    _uiSubTab = seg.selectedSegmentIndex;
    [self renderAll:NO];
}

-(void)syncLiveLabels {
    NSDictionary<NSNumber *, NSString *> *txt = @{
        @1:  [NSString stringWithFormat:@"%d%%", (int)roundf(_uiCfg.menuBarScale * 100)],
        @2:  [NSString stringWithFormat:@"%d px", (int)roundf(_uiCfg.menuBarLeftX)],
        @3:  [NSString stringWithFormat:@"%d px", (int)roundf(_uiCfg.menuBarTopY)],
        @4:  [NSString stringWithFormat:@"%d px", (int)roundf(_uiCfg.menuBarGap)],
        @5:  [NSString stringWithFormat:@"%d%%", (int)roundf(_uiCfg.padScale * 100)],
        @7:  [NSString stringWithFormat:@"%d%%", (int)roundf(_uiCfg.menuBarOpacity * 100)],
        @8:  [NSString stringWithFormat:@"%d%%", (int)roundf(_uiCfg.abxyScale * 100)],
        @9:  [NSString stringWithFormat:@"%d%%", (int)roundf(_uiCfg.abxyOpacity * 100)],
        @10: [NSString stringWithFormat:@"%d%%", (int)roundf(_uiCfg.abxySpacing * 100)],
        @11: [NSString stringWithFormat:@"%d%%", (int)roundf(_uiCfg.trigScale * 100)],
        @12: [NSString stringWithFormat:@"%d%%", (int)roundf(_uiCfg.trigOpacity * 100)],
        @13: [NSString stringWithFormat:@"%d%%", (int)roundf(_uiCfg.joyScale * 100)],
        @14: [NSString stringWithFormat:@"%d%%", (int)roundf(_uiCfg.joyOpacity * 100)],
        @15: [NSString stringWithFormat:@"%d%%", (int)roundf(_uiCfg.modalScale * 100)],
        @16: [NSString stringWithFormat:@"%d%%", (int)roundf(_uiCfg.drawerScale * 100)],
        @17: [NSString stringWithFormat:@"%d%%", (int)roundf((_mobileCfg ? _mobileCfg.buttonScale : 1.0f) * 100)],
        @18: (_mobileCfg && _mobileCfg.uiScaleOverride >= 0.73f)
            ? [NSString stringWithFormat:@"%d%%", (int)roundf(_mobileCfg.uiScaleOverride * 100)]
            : SDVL(@"Default", @"Mặc định"),
        @19: (!_mobileCfg || _mobileCfg.safePaddingPx < 0)
            ? SDVL(@"Auto", @"Tự động")
            : [NSString stringWithFormat:@"%ld px", (long)_mobileCfg.safePaddingPx],
        @20: [NSString stringWithFormat:@"%d%%", (int)roundf((_mobileCfg ? _mobileCfg.pixelOpacity : 1.0f) * 100)],
        @21: [NSString stringWithFormat:@"%d%%", (int)roundf((_mobileCfg ? _mobileCfg.joyDeadzone : 0.11f) * 100)],
        @22: [NSString stringWithFormat:@"%d%%", (int)roundf((_mobileCfg ? _mobileCfg.toolbarSize : 1.00f) * 100)],
        @23: [NSString stringWithFormat:@"%d%%", (int)roundf((_mobileCfg ? _mobileCfg.toolbarOpacity : 0.90f) * 100)],
        @24: (!_mobileCfg || _mobileCfg.toolbarVisibleRows <= 0)
            ? SDVL(@"Auto", @"Tự động")
            : [NSString stringWithFormat:@"%ld", (long)_mobileCfg.toolbarVisibleRows],
        @25: [NSString stringWithFormat:@"%d%%", (int)roundf((_mobileCfg ? _mobileCfg.hudOpacity : 0.90f) * 100)],
        @26: [NSString stringWithFormat:@"%d%%", (int)roundf((_mobileCfg ? _mobileCfg.hudScale : 1.00f) * 100)],
        @27: [NSString stringWithFormat:@"%d%%", (int)roundf((_mobileCfg ? _mobileCfg.topBarX : 0.055f) * 100)],
        @28: [NSString stringWithFormat:@"%d%%", (int)roundf((_mobileCfg ? _mobileCfg.topBarY : 0.028f) * 100)],
        @29: [NSString stringWithFormat:@"%d%%", (int)roundf((_mobileCfg ? _mobileCfg.pcKeyOpacity : 0.90f) * 100)],
        @30: [NSString stringWithFormat:@"%d%%", (int)roundf((_mobileCfg ? _mobileCfg.pcKeyScale : 1.00f) * 100)]
    };
    for (NSNumber *k in txt) {
        UILabel *l = _sliderLabels[k];
        if (l) l.text = txt[k];
    }
    if (_lblPreviewMeta) {
        _lblPreviewMeta.text = [NSString stringWithFormat:SDVL(@"%d%% · Opacity %d%% · L%d T%d", @"%d%% · Rõ %d%% · L%d T%d"),
            (int)roundf(_uiCfg.menuBarScale * 100), (int)roundf(_uiCfg.menuBarOpacity * 100),
            (int)roundf(_uiCfg.menuBarLeftX), (int)roundf(_uiCfg.menuBarTopY)];
    }
    if (_preview) [_preview updateWithConfig:_uiCfg];
    if (_hudPreview && _mobileCfg) {
        [_hudPreview updateWithMobileConfig:_mobileCfg];
        [self updateCustomHudPreviewMeta];
    }
}

-(void)sliderChanged:(UISlider *)sl {
    float q = roundf(sl.value * 20.0f) / 20.0f;
    switch (sl.tag) {
        case 1:  _uiCfg.menuBarScale   = sdvClampf(q, 0.55f, 2.20f); break;
        case 2:  _uiCfg.menuBarLeftX   = roundf(sl.value); break;
        case 3:  _uiCfg.menuBarTopY    = roundf(sl.value); break;
        case 4:  _uiCfg.menuBarGap     = roundf(sl.value); break;
        case 5:  _uiCfg.padScale       = sdvClampf(q, 0.50f, 2.00f); break;
        case 7:  _uiCfg.menuBarOpacity = sdvClampf(q, 0.10f, 1.00f); break;
        case 8:  _uiCfg.abxyScale      = sdvClampf(q, 0.50f, 2.20f); break;
        case 9:  _uiCfg.abxyOpacity    = sdvClampf(q, 0.05f, 1.00f); break;
        case 10: _uiCfg.abxySpacing    = sdvClampf(q, 0.60f, 1.80f); break;
        case 11: _uiCfg.trigScale      = sdvClampf(q, 0.50f, 2.20f); break;
        case 12: _uiCfg.trigOpacity    = sdvClampf(q, 0.05f, 1.00f); break;
        case 13: _uiCfg.joyScale       = sdvClampf(q, 0.50f, 2.20f); break;
        case 14: _uiCfg.joyOpacity     = sdvClampf(q, 0.05f, 1.00f); break;
        case 15: _uiCfg.modalScale     = sdvClampf(q, 1.00f, 2.00f); break;
        case 16: _uiCfg.drawerScale    = sdvClampf(q, 0.80f, 2.00f); break;
        case 17:
            if (!_mobileCfg) _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
            _mobileCfg.buttonScale = sdvClampf(q, 0.75f, 1.45f);
            [self syncLiveLabels];
            {
                NSTimeInterval nowM = NSDate.date.timeIntervalSinceReferenceDate;
                if (nowM - _lastLiveSave > 0.10) {
                    _lastLiveSave = nowM;
                    [_mobileCfg saveToDocuments:_root.path];
                }
            }
            return;
        case 18:
            if (!_mobileCfg) _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
            _mobileCfg.uiScaleOverride = (sl.value < 0.73f) ? 0.0f : sdvClampf(q, 0.75f, 2.00f);
            [self syncLiveLabels];
            {
                NSTimeInterval nowM = NSDate.date.timeIntervalSinceReferenceDate;
                if (nowM - _lastLiveSave > 0.10) {
                    _lastLiveSave = nowM;
                    [_mobileCfg saveToDocuments:_root.path];
                }
            }
            return;
        case 19:
            if (!_mobileCfg) _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
            _mobileCfg.safePaddingPx = (sl.value < 0.0f) ? -1 : MAX(0, MIN(80, (NSInteger)roundf(sl.value)));
            [self syncLiveLabels];
            {
                NSTimeInterval nowM = NSDate.date.timeIntervalSinceReferenceDate;
                if (nowM - _lastLiveSave > 0.10) {
                    _lastLiveSave = nowM;
                    [_mobileCfg saveToDocuments:_root.path];
                }
            }
            return;
        case 20:
            if (!_mobileCfg) _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
            _mobileCfg.pixelOpacity = sdvClampf(q, 0.25f, 1.00f);
            [self syncLiveLabels];
            {
                NSTimeInterval nowM = NSDate.date.timeIntervalSinceReferenceDate;
                if (nowM - _lastLiveSave > 0.10) {
                    _lastLiveSave = nowM;
                    [_mobileCfg saveToDocuments:_root.path];
                }
            }
            return;
        case 21:
            if (!_mobileCfg) _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
            _mobileCfg.joyDeadzone = sdvClampf(roundf(sl.value * 100.0f) / 100.0f, 0.05f, 0.25f);
            [self syncLiveLabels];
            {
                NSTimeInterval nowM = NSDate.date.timeIntervalSinceReferenceDate;
                if (nowM - _lastLiveSave > 0.10) {
                    _lastLiveSave = nowM;
                    [_mobileCfg saveToDocuments:_root.path];
                }
            }
            return;
        case 22:
            if (!_mobileCfg) _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
            if (!_mobileCfg.verticalToolbar) { _mobileCfg.verticalToolbar = YES; _tbAutoEnabledBySlider = YES; }
            _mobileCfg.toolbarSize = sdvClampf(q, 0.55f, 1.50f);
            [self syncLiveLabels];
            {
                NSTimeInterval nowM = NSDate.date.timeIntervalSinceReferenceDate;
                if (nowM - _lastLiveSave > 0.10) {
                    _lastLiveSave = nowM;
                    [_mobileCfg saveToDocuments:_root.path];
                }
            }
            return;
        case 23:
            if (!_mobileCfg) _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
            if (!_mobileCfg.verticalToolbar) { _mobileCfg.verticalToolbar = YES; _tbAutoEnabledBySlider = YES; }
            _mobileCfg.toolbarOpacity = sdvClampf(q, 0.20f, 1.00f);
            [self syncLiveLabels];
            {
                NSTimeInterval nowM = NSDate.date.timeIntervalSinceReferenceDate;
                if (nowM - _lastLiveSave > 0.10) {
                    _lastLiveSave = nowM;
                    [_mobileCfg saveToDocuments:_root.path];
                }
            }
            return;
        case 24:
            if (!_mobileCfg) _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
            if (!_mobileCfg.verticalToolbar) { _mobileCfg.verticalToolbar = YES; _tbAutoEnabledBySlider = YES; }
            _mobileCfg.toolbarVisibleRows = (sl.value < 3.5f) ? 0 : MAX(4, MIN(12, (NSInteger)roundf(sl.value)));
            [self syncLiveLabels];
            {
                NSTimeInterval nowM = NSDate.date.timeIntervalSinceReferenceDate;
                if (nowM - _lastLiveSave > 0.10) {
                    _lastLiveSave = nowM;
                    [_mobileCfg saveToDocuments:_root.path];
                }
            }
            return;
        case 25:
            if (!_mobileCfg) _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
            _mobileCfg.hudOpacity = sdvClampf(q, 0.15f, 1.00f);
            [self syncLiveLabels];
            {
                NSTimeInterval nowM = NSDate.date.timeIntervalSinceReferenceDate;
                if (nowM - _lastLiveSave > 0.10) { _lastLiveSave = nowM; [_mobileCfg saveToDocuments:_root.path]; }
            }
            return;
        case 26:
            if (!_mobileCfg) _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
            _mobileCfg.hudScale = sdvClampf(q, 0.65f, 1.50f);
            [self syncLiveLabels];
            {
                NSTimeInterval nowM = NSDate.date.timeIntervalSinceReferenceDate;
                if (nowM - _lastLiveSave > 0.10) { _lastLiveSave = nowM; [_mobileCfg saveToDocuments:_root.path]; }
            }
            return;
        case 27:
            if (!_mobileCfg) _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
            _mobileCfg.topBarX = sdvClampf(roundf(sl.value * 100.0f) / 100.0f, 0.01f, 0.85f);
            [self syncLiveLabels];
            {
                NSTimeInterval nowM = NSDate.date.timeIntervalSinceReferenceDate;
                if (nowM - _lastLiveSave > 0.10) { _lastLiveSave = nowM; [_mobileCfg saveToDocuments:_root.path]; }
            }
            return;
        case 28:
            if (!_mobileCfg) _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
            _mobileCfg.topBarY = sdvClampf(roundf(sl.value * 100.0f) / 100.0f, 0.005f, 0.90f);
            [self syncLiveLabels];
            {
                NSTimeInterval nowM = NSDate.date.timeIntervalSinceReferenceDate;
                if (nowM - _lastLiveSave > 0.10) { _lastLiveSave = nowM; [_mobileCfg saveToDocuments:_root.path]; }
            }
            return;
        case 29:
            if (!_mobileCfg) _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
            _mobileCfg.pcKeyOpacity = sdvClampf(q, 0.15f, 1.00f);
            [self syncLiveLabels];
            {
                NSTimeInterval nowM = NSDate.date.timeIntervalSinceReferenceDate;
                if (nowM - _lastLiveSave > 0.10) { _lastLiveSave = nowM; [_mobileCfg saveToDocuments:_root.path]; }
            }
            return;
        case 30:
            if (!_mobileCfg) _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
            _mobileCfg.pcKeyScale = sdvClampf(q, 0.65f, 1.50f);
            [self syncLiveLabels];
            {
                NSTimeInterval nowM = NSDate.date.timeIntervalSinceReferenceDate;
                if (nowM - _lastLiveSave > 0.10) { _lastLiveSave = nowM; [_mobileCfg saveToDocuments:_root.path]; }
            }
            return;
    }
    [self syncLiveLabels];
    NSTimeInterval now = NSDate.date.timeIntervalSinceReferenceDate;
    if (now - _lastLiveSave > 0.10) {
        _lastLiveSave = now;
        [_uiCfg saveToDocuments:_root.path];
    }
}

-(void)sliderEnded:(UISlider *)sl {
    if (sl.tag >= 17 && sl.tag <= 30) {
        [_mobileCfg saveToDocuments:_root.path];
        if (_tbAutoEnabledBySlider) {
            _tbAutoEnabledBySlider = NO;
            [self renderAll:NO];
        }
        return;
    }
    [_uiCfg saveToDocuments:_root.path];
}

// ---- v2.0.3 Custom Self-Made HUD & PC Key Studio Helpers & Handlers ----
-(void)updateCustomHudPreviewMeta {
    if (!_hudPreviewMetaLbl || !_mobileCfg) return;
    BOOL pcFocus = _hudPreview && _hudPreview.pcKeysFocusMode;
    NSInteger st = pcFocus ? (_mobileCfg.pcKeySyncHud ? _mobileCfg.hudStyle : _mobileCfg.pcKeyStyle) : _mobileCfg.hudStyle;
    float op = pcFocus ? (_mobileCfg.pcKeySyncHud ? _mobileCfg.hudOpacity : _mobileCfg.pcKeyOpacity) : _mobileCfg.hudOpacity;
    float sc = pcFocus ? _mobileCfg.pcKeyScale : _mobileCfg.hudScale;
    NSString *hex = pcFocus ? (_mobileCfg.pcKeySyncHud ? _mobileCfg.hudColorHex : _mobileCfg.pcKeyColorHex) : _mobileCfg.hudColorHex;
    NSString *stStr = (st == 1) ? SDVL(@"Smooth", @"Thường") : @"Pixel";
    _hudPreviewMetaLbl.text = [NSString stringWithFormat:@"%@ · #%@ · %d%% · %d%%",
        stStr, hex ?: @"6B4423", (int)roundf(op * 100), (int)roundf(sc * 100)];
}

-(UIView *)buildColorSwatchesRowForTarget:(NSInteger)target currentHex:(NSString *)currentHex {
    NSArray<NSDictionary *> *presets = @[
        @{@"h": @"6B4423", @"n": @"Wood"},
        @{@"h": @"242B3D", @"n": @"Slate"},
        @{@"h": @"1B6B5A", @"n": @"Emerald"},
        @{@"h": @"1D5FA8", @"n": @"Ocean"},
        @{@"h": @"693B9E", @"n": @"Amethyst"},
        @{@"h": @"B84A6F", @"n": @"Sakura"},
        @{@"h": @"B8841E", @"n": @"Gold"},
        @{@"h": @"E8EDF5", @"n": @"Glass"}
    ];
    NSString *cur = [SDVMobileCtrlConfig normalizeHex:currentHex fallback:(target == 1 ? @"693B9E" : @"6B4423")];
    UIStackView *wrap = mkVStack(6);
    UIStackView *hdr = mkHStack(6);
    [hdr addArrangedSubview:mkLabel(SDVL(@"Color Theme", @"Màu sắc"), 13, UIFontWeightMedium, kInkPrimary)];
    [hdr addArrangedSubview:[UIView new]];
    UILabel *hexBadge = mkBadgePill([@"#" stringByAppendingString:cur], kBgCardSubtle, kInkSecondary, 11);
    hexBadge.font = iosMonoDigits(11, UIFontWeightSemibold);
    [hdr addArrangedSubview:hexBadge];
    [wrap addArrangedSubview:hdr];

    UIStackView *row = mkHStack(7);
    for (NSUInteger i = 0; i < presets.count; i++) {
        NSString *hx = presets[i][@"h"];
        BOOL sel = [hx isEqualToString:cur];
        UIButton *sw = [UIButton buttonWithType:UIButtonTypeCustom];
        sw.backgroundColor = sdvHexToUIColor(hx, rgb(0x6B4423));
        sw.layer.cornerRadius = 13.0;
        sw.layer.borderWidth = sel ? 2.5 : 1.0;
        sw.layer.borderColor = sel ? kTintBlue.CGColor : [UIColor colorWithWhite:0.5 alpha:0.35].CGColor;
        sw.accessibilityValue = hx;
        sw.tag = (target == 1 ? 8200 : 8100) + (NSInteger)i;
        sw.translatesAutoresizingMaskIntoConstraints = NO;
        [sw.widthAnchor constraintEqualToConstant:26.0].active = YES;
        [sw.heightAnchor constraintEqualToConstant:26.0].active = YES;
        if (sel) {
            UIImageView *chk = [[UIImageView alloc] initWithImage:sfIcon(@"checkmark", 11.5, UIImageSymbolWeightBold)];
            chk.tintColor = sdvColorIsLight(sw.backgroundColor) ? rgb(0x1A1C24) : UIColor.whiteColor;
            chk.translatesAutoresizingMaskIntoConstraints = NO;
            [sw addSubview:chk];
            [NSLayoutConstraint activateConstraints:@[
                [chk.centerXAnchor constraintEqualToAnchor:sw.centerXAnchor],
                [chk.centerYAnchor constraintEqualToAnchor:sw.centerYAnchor]
            ]];
        }
        [sw addTarget:self action:@selector(hudColorSwatchTapped:) forControlEvents:UIControlEventTouchUpInside];
        [row addArrangedSubview:sw];
    }
    [row addArrangedSubview:[UIView new]];
    SDVAppleButton *hexBtn = mkIOSButton(@"#HEX", nil, [kTintBlue colorWithAlphaComponent:0.13], kTintBlue, 11.5, UIEdgeInsetsMake(5, 8, 5, 8));
    hexBtn.tag = target;
    [hexBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
    [hexBtn addTarget:self action:@selector(hudCustomHexTapped:) forControlEvents:UIControlEventTouchUpInside];
    [row addArrangedSubview:hexBtn];
    [wrap addArrangedSubview:row];
    return wrap;
}

-(void)hudStyleChanged:(UISegmentedControl *)seg {
    _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
    _mobileCfg.hudStyle = (seg.selectedSegmentIndex == 1) ? 1 : 0;
    [_mobileCfg saveToDocuments:_root.path];
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    if (_hudPreview) [_hudPreview updateWithMobileConfig:_mobileCfg];
    [self updateCustomHudPreviewMeta];
}

-(void)pcKeyStyleChanged:(UISegmentedControl *)seg {
    _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
    _mobileCfg.pcKeyStyle = (seg.selectedSegmentIndex == 1) ? 1 : 0;
    [_mobileCfg saveToDocuments:_root.path];
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    if (_hudPreview) [_hudPreview updateWithMobileConfig:_mobileCfg];
    [self updateCustomHudPreviewMeta];
}

-(void)hudColorSwatchTapped:(UIButton *)btn {
    NSString *hx = btn.accessibilityValue;
    if (!hx.length) return;
    _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
    if (btn.tag >= 8200) _mobileCfg.pcKeyColorHex = hx;
    else _mobileCfg.hudColorHex = hx;
    [_mobileCfg saveToDocuments:_root.path];
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    [self renderAll:NO];
}

-(void)hudCustomHexTapped:(UIButton *)btn {
    NSInteger target = btn.tag;
    _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
    NSString *cur = (target == 1) ? _mobileCfg.pcKeyColorHex : _mobileCfg.hudColorHex;
    UIAlertController *ac = [UIAlertController alertControllerWithTitle:SDVL(@"Custom HEX Color", @"Nhập mã màu HEX")
        message:SDVL(@"Enter a 6-digit hex color (e.g. 2E7D32 or FF6B6B).", @"Nhập mã màu 6 ký tự HEX (ví dụ: 2E7D32 hoặc FF6B6B).")
        preferredStyle:UIAlertControllerStyleAlert];
    [ac addTextFieldWithConfigurationHandler:^(UITextField *tf) {
        tf.text = cur ?: @"6B4423";
        tf.placeholder = @"6B4423";
        tf.autocapitalizationType = UITextAutocapitalizationTypeAllCharacters;
        tf.autocorrectionType = UITextAutocorrectionTypeNo;
    }];
    [ac addAction:[UIAlertAction actionWithTitle:SDVL(@"Cancel", @"Hủy") style:UIAlertActionStyleCancel handler:nil]];
    [ac addAction:[UIAlertAction actionWithTitle:SDVL(@"Apply", @"Áp dụng") style:UIAlertActionStyleDefault handler:^(UIAlertAction *a) {
        (void)a;
        NSString *raw = ac.textFields.firstObject.text ?: @"";
        NSString *norm = [SDVMobileCtrlConfig normalizeHex:raw fallback:nil];
        if (!norm.length) {
            self->_message = SDVL(@"Invalid HEX color — use 6 hex digits (0–9, A–F).", @"Mã HEX chưa hợp lệ — hãy nhập đúng 6 ký tự (0–9, A–F).");
            self->_messageIsError = YES;
            [self renderAll:NO];
            return;
        }
        self->_mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:self->_root.path];
        if (target == 1) self->_mobileCfg.pcKeyColorHex = norm;
        else self->_mobileCfg.hudColorHex = norm;
        [self->_mobileCfg saveToDocuments:self->_root.path];
        [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeSuccess];
        [self renderAll:NO];
    }]];
    [self presentSafely:ac];
}

-(void)hudPosPresetTapped:(UIButton *)btn {
    _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
    if (btn.tag == 0) { _mobileCfg.topBarX = 0.055f; _mobileCfg.topBarY = 0.028f; }
    else if (btn.tag == 1) { _mobileCfg.topBarX = 0.24f; _mobileCfg.topBarY = 0.028f; }
    else { _mobileCfg.topBarX = 0.055f; _mobileCfg.topBarY = 0.86f; }
    [_mobileCfg saveToDocuments:_root.path];
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    [self renderAll:NO];
}

-(void)hudButtonChipTapped:(UIButton *)btn {
    NSInteger bit = btn.tag - 7100;
    if (bit < 0 || bit > 6) return;
    _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
    _mobileCfg.hudMask = (_mobileCfg.hudMask ^ (1 << bit)) & 127;
    [_mobileCfg saveToDocuments:_root.path];
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    [self renderAll:NO];
}

-(void)resetCustomHudTapped {
    _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
    [_mobileCfg resetHudAppearanceDefaults];
    [_mobileCfg saveToDocuments:_root.path];
    [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeSuccess];
    _message = SDVL(@"Restored default Custom HUD & PC Key style.", @"Đã đặt lại mặc định giao diện HUD & Phím PC.");
    _messageIsError = NO;
    [self renderAll:NO];
}

-(void)toolbarSideChanged:(UISegmentedControl *)seg {
    _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
    _mobileCfg.verticalToolbar = YES;
    _mobileCfg.toolbarSide = (seg.selectedSegmentIndex == 1) ? 1 : 0;
    [_mobileCfg saveToDocuments:_root.path];
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    [self renderAll:NO];
}

-(void)toolbarColumnsChanged:(UISegmentedControl *)seg {
    _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
    _mobileCfg.verticalToolbar = YES;
    _mobileCfg.toolbarColumns = MAX(1, MIN(3, seg.selectedSegmentIndex + 1));
    [_mobileCfg saveToDocuments:_root.path];
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    [self renderAll:NO];
}

-(void)editToolbarLayoutTapped {
    if (_veil) return;
    _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
    if (!_mobileCfg.verticalToolbar) {
        _mobileCfg.verticalToolbar = YES;
        [_mobileCfg saveToDocuments:_root.path];
    }
    [self enterMobileEditLayoutTapped];
}

-(void)batterySaverFpsChanged:(UISegmentedControl *)seg {
    _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
    NSInteger idx = seg.selectedSegmentIndex;
    // Seg 0 = 60 FPS (0), Seg 1 = 45 FPS (2), Seg 2 = 30 FPS (1) — preserves backwards compatibility with saver30fps=1!
    _mobileCfg.batterySaverFpsMode = (idx == 1) ? 2 : ((idx == 2) ? 1 : 0);
    [_mobileCfg saveToDocuments:_root.path];
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
}

-(void)menuFpsChanged:(UISegmentedControl *)seg {
    _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
    _mobileCfg.menuFps30 = (seg.selectedSegmentIndex == 1);
    [_mobileCfg saveToDocuments:_root.path];
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
}

-(void)autoSaveMinutesChanged:(UISegmentedControl *)seg {
    _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
    NSInteger map[4] = {0, 3, 5, 10};
    NSInteger idx = seg.selectedSegmentIndex;
    _mobileCfg.autoSaveMinutes = (idx >= 0 && idx < 4) ? map[idx] : 0;
    [_mobileCfg saveToDocuments:_root.path];
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
}

-(void)mobileModeChanged:(UISegmentedControl *)seg {
    if (!_mobileCfg) _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
    NSInteger idx = seg.selectedSegmentIndex;
    _mobileCfg.mode = MAX(1, MIN(4, idx + 1));
    [_mobileCfg saveToDocuments:_root.path];
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    [self renderAll:NO];
}

-(void)enterMobileEditLayoutTapped {
    if (_veil) return;
    [SDVMobileCtrlConfig triggerEditLayoutInDocs:_root.path];
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleMedium] impactOccurred];
#ifdef GARDEN_IN_GAME
    [self closeManager];
#endif
}

-(void)deleteCustomPcKeyTapped:(UIButton *)btn {
    NSInteger kid = btn.tag - 5000;
    if (kid <= 0) return;
    _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
    [_mobileCfg removeCustomKeyWithId:kid];
    [_mobileCfg saveToDocuments:_root.path];
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    [self renderAll:NO];
}

-(void)openAddPcKeySheet {
    if (_veil) return;
    _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
    _showPcKeyPicker = !_showPcKeyPicker;
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    [self renderAll:NO];
}

-(void)pcKeyGridButtonTapped:(UIButton *)btn {
    if (_veil) return;
    NSInteger keyCode = btn.tag - 6000;
    NSString *label = btn.accessibilityValue ?: @"KEY";
    if (keyCode <= 0) return;
    _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
    if (_mobileCfg.customKeys.count >= 16) {
        _message = SDVL(@"Maximum of 16 custom PC keys reached.", @"Đã đạt tối đa 16 nút phím PC.");
        _messageIsError = YES;
        [self renderAll:NO];
        return;
    }
    [_mobileCfg addCustomKeyLabel:label keyCode:keyCode];
    [_mobileCfg saveToDocuments:_root.path];
    _message = [NSString stringWithFormat:SDVL(@"Added [%@] key! Use Edit Layout to move or resize it.", @"Đã thêm nút [%@]! Bấm Edit Layout để chỉnh vị trí & cỡ."), label];
    _messageIsError = NO;
    [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeSuccess];
    [self renderAll:NO];
}

static BOOL sdvResolveXnaKeyString(NSString *rawKey, NSString **outLabel, NSInteger *outCode) {
    if (![rawKey isKindOfClass:NSString.class] || !rawKey.length) return NO;
    // Take first primary token if keybind list e.g. "LeftShift + F1, J" -> last key in chord or first standalone key
    NSString *firstBind = [[rawKey componentsSeparatedByString:@","].firstObject stringByTrimmingCharactersInSet:NSCharacterSet.whitespaceAndNewlineCharacterSet];
    NSArray<NSString *> *chordParts = [firstBind componentsSeparatedByString:@"+"];
    NSString *tok = [[chordParts.lastObject ?: firstBind stringByTrimmingCharactersInSet:NSCharacterSet.whitespaceAndNewlineCharacterSet] uppercaseString];
    if (!tok.length || [tok isEqualToString:@"NONE"]) return NO;

    if (tok.length == 1) {
        unichar c = [tok characterAtIndex:0];
        if (c >= 'A' && c <= 'Z') { *outLabel = tok; *outCode = (NSInteger)c; return YES; }
        if (c >= '0' && c <= '9') { *outLabel = tok; *outCode = (NSInteger)c; return YES; }
    }
    if ([tok hasPrefix:@"D"] && tok.length == 2 && [tok characterAtIndex:1] >= '0' && [tok characterAtIndex:1] <= '9') {
        NSString *d = [tok substringFromIndex:1];
        *outLabel = d; *outCode = (NSInteger)[d characterAtIndex:0]; return YES;
    }
    if ([tok hasPrefix:@"F"] && tok.length >= 2 && tok.length <= 3) {
        NSInteger fn = [[tok substringFromIndex:1] integerValue];
        if (fn >= 1 && fn <= 12) { *outLabel = tok; *outCode = 111 + fn; return YES; }
    }
    NSDictionary<NSString *, NSArray *> *named = @{
        @"BACK": @[@"BCK", @8], @"BACKSPACE": @[@"BCK", @8],
        @"TAB": @[@"TAB", @9], @"ENTER": @[@"ENT", @13], @"RETURN": @[@"ENT", @13],
        @"ESCAPE": @[@"ESC", @27], @"ESC": @[@"ESC", @27], @"SPACE": @[@"SPC", @32],
        @"LEFTSHIFT": @[@"SHFT", @160], @"RIGHTSHIFT": @[@"SHFT", @160],
        @"LEFTCONTROL": @[@"CTRL", @162], @"RIGHTCONTROL": @[@"CTRL", @162],
        @"LEFTALT": @[@"ALT", @164], @"RIGHTALT": @[@"ALT", @164],
        @"OEMTILDE": @[@"~", @192], @"OEMMINUS": @[@"-", @189], @"OEMPLUS": @[@"+", @187],
        @"OEMOPENBRACKETS": @[@"[", @219], @"OEMCLOSEBRACKETS": @[@"]", @221]
    };
    NSArray *hit = named[tok];
    if (hit) {
        *outLabel = hit[0];
        *outCode = [hit[1] integerValue];
        return YES;
    }
    return NO;
}

-(NSArray<NSDictionary *> *)detectInstalledModHotkeys {
    NSArray<NSDictionary *> *cat = _catalog.count ? _catalog : (_root.path.length ? modCatalog(_root.path) : @[]);
    if (!cat.count) return @[];
    if (!_mobileCfg) _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];

    NSMutableSet<NSNumber *> *existingCodes = [NSMutableSet set];
    for (SDVCustomKeyEntry *ce in _mobileCfg.customKeys) [existingCodes addObject:@(ce.keyCode)];

    NSDictionary<NSString *, NSDictionary *> *knownMods = @{
        @"cjbok.cheatsmenu":          @{@"short": @"CJB Cheats",    @"keys": @[@"OpenMenuKey"],               @"defL": @"P",   @"defK": @80},
        @"cjbok.itemspawner":         @{@"short": @"CJB Spawner",   @"keys": @[@"ShowMenuKey"],               @"defL": @"I",   @"defK": @73},
        @"pathoschild.lookupanything":@{@"short": @"Lookup Anything",@"keys": @[@"ToggleLookup", @"Keys.ToggleLookup"], @"defL": @"F1", @"defK": @112},
        @"annosz.uiinfosuite2":       @{@"short": @"UI Info Suite 2",@"keys": @[@"OpenCalendarAndQuestKeybind"], @"defL": @"F2", @"defK": @113},
        @"bouhm.npcmaplocations":     @{@"short": @"NPC Map",       @"keys": @[@"MenuKey"],                   @"defL": @"M",   @"defK": @77},
        @"pathoschild.tractormod":    @{@"short": @"Tractor Mod",   @"keys": @[@"SummonKey", @"Controls.SummonTractor"], @"defL": @"BCK", @"defK": @8},
        @"pathoschild.automate":      @{@"short": @"Automate",      @"keys": @[@"ToggleOverlayKey", @"Controls.ToggleOverlay"], @"defL": @"U", @"defK": @85},
        @"cantorsdust.timespeed":     @{@"short": @"TimeSpeed",     @"keys": @[@"FreezeTimeKey", @"Keys.FreezeTime"], @"defL": @"N", @"defK": @78}
    };

    NSMutableArray<NSDictionary *> *out = [NSMutableArray array];
    NSMutableSet<NSNumber *> *seenCodes = [NSMutableSet set];
    for (NSDictionary *m in cat) {
        if (![m[@"enabled"] boolValue] || [m[@"protected"] boolValue]) continue;
        NSString *uidLow = [m[@"uniqueID"] isKindOfClass:NSString.class] ? [m[@"uniqueID"] lowercaseString] : @"";
        NSDictionary *spec = knownMods[uidLow];
        NSString *cfgPath = [m[@"configPath"] isKindOfClass:NSString.class] ? m[@"configPath"] : @"";
        NSDictionary *cfgJson = nil;
        if (cfgPath.length && [fm() fileExistsAtPath:cfgPath]) {
            @try {
                id parsed = jsonAt(cfgPath);
                if ([parsed isKindOfClass:NSDictionary.class]) cfgJson = parsed;
            } @catch (NSException *ex) { }
        }

        if (spec) {
            NSString *lbl = spec[@"defL"];
            NSInteger code = [spec[@"defK"] integerValue];
            if (cfgJson) {
                for (NSString *kp in spec[@"keys"]) {
                    NSArray<NSString *> *segs = [kp componentsSeparatedByString:@"."];
                    id cur = cfgJson;
                    for (NSString *s in segs) {
                        if ([cur isKindOfClass:NSDictionary.class]) cur = dictValueCI(cur, s);
                        else { cur = nil; break; }
                    }
                    NSString *candL = nil; NSInteger candK = 0;
                    if ([cur isKindOfClass:NSString.class] && sdvResolveXnaKeyString(cur, &candL, &candK)) {
                        lbl = candL; code = candK; break;
                    }
                }
            }
            if (code > 0 && ![seenCodes containsObject:@(code)]) {
                [seenCodes addObject:@(code)];
                [out addObject:@{
                    @"modName": spec[@"short"],
                    @"label": lbl,
                    @"keyCode": @(code),
                    @"alreadyBound": @([existingCodes containsObject:@(code)])
                }];
            }
        } else if (cfgJson) {
            for (NSString *k in cfgJson.allKeys) {
                if (![k isKindOfClass:NSString.class]) continue;
                NSString *kl = k.lowercaseString;
                if ([kl hasSuffix:@"key"] || [kl hasSuffix:@"keybind"] || [kl hasSuffix:@"hotkey"]) {
                    NSString *candL = nil; NSInteger candK = 0;
                    if ([cfgJson[k] isKindOfClass:NSString.class] && sdvResolveXnaKeyString(cfgJson[k], &candL, &candK)) {
                        if (candK > 0 && ![seenCodes containsObject:@(candK)]) {
                            [seenCodes addObject:@(candK)];
                            [out addObject:@{
                                @"modName": m[@"name"] ?: uidLow,
                                @"label": candL,
                                @"keyCode": @(candK),
                                @"alreadyBound": @([existingCodes containsObject:@(candK)])
                            }];
                        }
                        break;
                    }
                }
            }
        }
    }
    return out;
}

-(void)autoBindModHotkeysTapped {
    if (_veil) return;
    _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
    NSArray<NSDictionary *> *detected = [self detectInstalledModHotkeys];
    NSUInteger added = 0;
    NSMutableArray<NSString *> *addedLabels = [NSMutableArray array];
    for (NSDictionary *mk in detected) {
        if ([mk[@"alreadyBound"] boolValue]) continue;
        if (_mobileCfg.customKeys.count >= 16) break;
        NSString *lbl = mk[@"label"] ?: @"KEY";
        NSInteger kc = [mk[@"keyCode"] integerValue];
        if (kc > 0) {
            [_mobileCfg addCustomKeyLabel:lbl keyCode:kc];
            [addedLabels addObject:lbl];
            added++;
        }
    }
    if (added > 0) {
        [_mobileCfg saveToDocuments:_root.path];
        _message = [NSString stringWithFormat:SDVL(@"Bound %lu mod hotkeys (%@)! Use Edit Layout to reposition.", @"Đã gắn %lu phím tắt Mod (%@)! Bấm Edit Layout nếu muốn dời vị trí."), (unsigned long)added, [addedLabels componentsJoinedByString:@", "]];
        _messageIsError = NO;
        [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeSuccess];
    } else {
        _message = (_mobileCfg.customKeys.count >= 16) ? SDVL(@"Maximum of 16 custom PC keys reached.", @"Đã đầy tối đa 16 nút phím PC.") : SDVL(@"All detected mod hotkeys are already bound.", @"Tất cả phím tắt Mod đã có sẵn trên màn hình.");
        _messageIsError = (_mobileCfg.customKeys.count >= 16);
    }
    [self renderAll:NO];
}

-(void)applyPreset:(UIButton *)btn {
    float presetVals[4] = {0.75f, 1.00f, 1.35f, 1.75f};
    NSInteger idx = btn.tag - 100;
    if (idx < 0 || idx > 3) return;
    _uiCfg.menuBarScale = presetVals[idx];
    [_uiCfg saveToDocuments:_root.path];
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    [self renderAll:NO];
}

-(void)applyModalPreset:(UIButton *)btn {
    float vals[3] = {1.25f, 1.55f, 1.85f};
    float dVals[3] = {1.15f, 1.35f, 1.65f};
    NSInteger idx = btn.tag - 150;
    if (idx < 0 || idx > 2) return;
    _uiCfg.modalScale = vals[idx];
    _uiCfg.drawerScale = dVals[idx];
    [_uiCfg saveToDocuments:_root.path];
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    [self renderAll:NO];
}

-(void)uiSwitchChanged:(UISwitch *)sw {
    SDVAnimatedIconBadge *rowBadge = objc_getAssociatedObject(sw, "sdvRowBadge");
    if (rowBadge) [rowBadge playTapBounce];
    if (sw.tag == 20) {
        [SDVRamMonitor.shared setHudEnabled:sw.isOn];
        [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
        return;
    }
    if (sw.tag == 22) {
        [SDVRamMonitor.shared setRamAlertEnabled:sw.isOn];
        [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
        return;
    }
    if (sw.tag == 21) {
        [SDVRamMonitor.shared savePerfConfig:1 trimLogs:sw.isOn toDocs:_root.path];
        [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
        _message = sw.isOn
            ? SDVL(@"Verbose TRACE log trimming enabled.", @"Đã bật lọc giảm log TRACE thừa.")
            : SDVL(@"Full TRACE logging enabled.", @"Đã tắt lọc log TRACE (ghi đầy đủ).");
        _messageIsError = NO;
        [self renderAll:NO];
        return;
    }
    if (sw.tag >= 30 && sw.tag <= 56) {
        _mobileCfg = [SDVMobileCtrlConfig loadFromDocuments:_root.path];
        switch (sw.tag) {
            case 30: _mobileCfg.autoTool = sw.isOn; break;
            case 31: _mobileCfg.autoAttack = sw.isOn; break;
            case 32: _mobileCfg.pinchZoom = sw.isOn; break;
            case 33: _mobileCfg.showTouchHint = sw.isOn; break;
            case 34: _mobileCfg.showTopUtility = sw.isOn; break;
            case 35: _mobileCfg.swapRightButtons = sw.isOn; break;
            case 36: _mobileCfg.mobileShopAndDrag = sw.isOn; break;
            case 37: _mobileCfg.autoKeyboard = sw.isOn; break;
            case 38: _mobileCfg.safeCrafting = sw.isOn; break;
            case 39: _mobileCfg.reduceWeather = sw.isOn; break;
            case 40: _mobileCfg.showEmoteButton = sw.isOn; break;
            case 41: _mobileCfg.autoRepeat = sw.isOn; break;
            case 42: _mobileCfg.restoreToolAfterAuto = sw.isOn; break;
            case 43: _mobileCfg.showSpecButton = sw.isOn; break;
            case 44: _mobileCfg.autoCombatMode = sw.isOn; break;
            case 45: _mobileCfg.autoPauseOnBackground = sw.isOn; break;
            case 46: _mobileCfg.fishingHaptic = sw.isOn; break;
            case 47: _mobileCfg.safeDialogueAndTooltip = sw.isOn; break;
            case 48: _mobileCfg.verticalToolbar = sw.isOn; break;
            case 49: _mobileCfg.batterySaverFpsMode = sw.isOn ? 1 : 0; break;
            case 50: _mobileCfg.autoHideOnGamepad = sw.isOn; break;
            case 51: _mobileCfg.leftHandedMobile = sw.isOn; break;
            case 52: _mobileCfg.respectMuteSwitch = sw.isOn; break;
            case 53: _mobileCfg.showToolHitLocation = sw.isOn; break;
            case 54: _mobileCfg.pureGamepadMode = sw.isOn; break;
            case 55: _mobileCfg.auroraBackdrop = sw.isOn; break;
            case 56: _mobileCfg.pcKeySyncHud = sw.isOn; break;
        }
        [_mobileCfg saveToDocuments:_root.path];
        [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
        if (sw.tag == 54) {
            _message = sw.isOn
                ? SDVL(@"Pure Gamepad Mode enabled — takes effect next time you open Garden Launcher.", @"Đã bật Chế độ Tay cầm thuần — có hiệu lực vào lần mở app tiếp theo.")
                : SDVL(@"Pure Gamepad Mode disabled — touch controls restore next time you open Garden Launcher.", @"Đã tắt Chế độ Tay cầm thuần — cảm ứng ảo khôi phục vào lần mở app tiếp theo.");
            _messageIsError = NO;
            [self renderAll:NO];
            return;
        }
        if (sw.tag == 48 || sw.tag == 56) [self renderAll:NO];
        else if ((sw.tag == 34 || sw.tag == 40) && _hudPreview) [_hudPreview updateWithMobileConfig:_mobileCfg];
        return;
    }
    switch (sw.tag) {
        case 10: _uiCfg.showKeyboardBtn = sw.isOn; break;
        case 11: _uiCfg.showMenuBtn = sw.isOn; break;
        case 12: _uiCfg.showHotkeyDrawerBtn = sw.isOn; break;
        case 13: _uiCfg.leftHanded = sw.isOn; break;
    }
    [_uiCfg saveToDocuments:_root.path];
    [self syncLiveLabels];
}

-(void)forceGcNowTapped {
    [SDVRamMonitor.shared triggerManualGCInDocs:_root.path];
    [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeSuccess];
    _message = SDVL(@"Triggered RAM & VRAM cleanup (Compacting GC).", @"Đã gửi lệnh Dọn RAM & nén bộ nhớ (Compacting GC).");
    _messageIsError = NO;
    [self renderAll:NO];
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, (int64_t)(0.6 * NSEC_PER_SEC)), dispatch_get_main_queue(), ^{
        [self refreshRamCardNow];
    });
}

-(void)refreshRamCardNow {
    if (!_ramHeadlineLbl || !_ramDetailLbl) return;
    SDVRamSnapshot s = [SDVRamMonitor.shared sample];
    UIColor *col = (s.usagePct >= 90.0) ? kTintRed : ((s.usagePct >= 85.0) ? kTintOrange : kTintGreen);
    _ramHeadlineLbl.text = [NSString stringWithFormat:@"%@ / %@ (%.0f%%)", sdvFmtMemMB(s.usedBytes), sdvFmtMemMB(s.budgetBytes), s.usagePct];
    _ramHeadlineLbl.textColor = col;
    _ramDetailLbl.text = [NSString stringWithFormat:SDVL(@"Free: %@ · Peak: %@ · Device: %.1f GB · %@", @"Dư: %@ · Peak: %@ · Máy: %.1f GB · %@"),
        sdvFmtMemMB(s.availBytes), sdvFmtMemMB(s.peakBytes), (double)s.deviceBytes / (1024.0 * 1024.0 * 1024.0), sdvThermalLabel(s.thermal)];
    _ramBarFill.backgroundColor = col;
    CGFloat trackW = _ramBarTrack.bounds.size.width;
    if (trackW > 8) {
        CGFloat frac = MAX(0.02, MIN(1.0, s.usagePct / 100.0));
        _ramBarFillW.constant = trackW * frac;
    }
}

-(void)resetRamPeakTapped {
    [SDVRamMonitor.shared resetPeak];
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    [self refreshRamCardNow];
}

-(void)resetRamHudPosTapped {
    [SDVRamMonitor.shared resetHudOffset];
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    _message = SDVL(@"Centered the floating RAM & FPS HUD.", @"Đã đưa thanh đo RAM & FPS về giữa mép trên.");
    _messageIsError = NO;
    [self renderAll:NO];
}

-(void)mouseModeChanged:(UISegmentedControl *)seg {
    _uiCfg.mouseMode = seg.selectedSegmentIndex;
    [_uiCfg saveToDocuments:_root.path];
}

-(void)resetUiConfig {
    [_uiCfg resetDefaults];
    [_uiCfg saveToDocuments:_root.path];
    _message = SDVL(@"Restored default control layout.", @"Đã khôi phục mặc định bố cục nút bấm.");
    _messageIsError = NO;
    [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeSuccess];
    [self renderAll:NO];
}

// ============================================================
// TAB 4: CO-OP LAN / IP (iOS / iPadOS 14 - 27+)
// ============================================================
-(void)renderCoopTab {
    NSArray<NSDictionary *> *ifaces = sdvLocalIPv4Interfaces();

    UIStackView *hdrBox = mkVStack(10);
    UIStackView *hdrTop = mkHStack(8);
    UIView *wifiWrap = [UIView new];
    wifiWrap.translatesAutoresizingMaskIntoConstraints = NO;
    [wifiWrap.widthAnchor constraintEqualToConstant:32].active = YES;
    [wifiWrap.heightAnchor constraintEqualToConstant:32].active = YES;
    if (ifaces.count > 0) {
        SDVRadarPulseView *radar = [[SDVRadarPulseView alloc] initWithColor:kTintTeal];
        [wifiWrap addSubview:radar];
        pinAll(radar, wifiWrap, 0);
    }
    SDVAnimatedIconBadge *wifiBadge = mkAnimatedIconBadge(@"wifi", kTintTeal, 32, SDVIconAnimPulse);
    [wifiWrap addSubview:wifiBadge];
    pinAll(wifiBadge, wifiWrap, 0);
    [hdrTop addArrangedSubview:wifiWrap];
    [hdrTop addArrangedSubview:mkLabel(SDVL(@"Co-op LAN / Direct IP", @"Co-op LAN / IP trực tiếp"), 15.5, UIFontWeightSemibold, kInkPrimary)];
    [hdrTop addArrangedSubview:mkFeatureInfoButton(
        SDVL(@"How to Connect Co-op", @"Hướng dẫn kết nối Co-op"),
        SDVL(@"• Same Wi-Fi (LAN): Host goes to Co-op → Host and shares their Wi-Fi IP below. Guest goes to Co-op → Join LAN → tap KEY to enter the IP.\n• Online (Tailscale / ZeroTier): Join the same virtual network and enter the 100.x.x.x IP.\n• Both devices need Stardew 1.6.15, matching gameplay mods (#COOP code), and an empty Cabin on the host farm.",
             @"• Cùng Wi-Fi (LAN): Host vào Co-op → Host rồi gửi IP Wi-Fi bên dưới. Máy kia vào Co-op → Join LAN → bấm KEY nhập IP.\n• Online khác mạng: Cả 2 vào chung mạng ảo Tailscale hoặc ZeroTier rồi nhập IP (100.x.x.x).\n• Cần trùng bản 1.6.15, trùng mã mod #COOP và farm máy Host phải có sẵn nhà phụ (Cabin)."),
        @"wifi", kTintTeal)];
    [hdrTop addArrangedSubview:[UIView new]];
    [hdrTop addArrangedSubview:mkBadgePill(@"UDP 24642", [kTintTeal colorWithAlphaComponent:0.14], kTintTeal, 11)];
    [hdrBox addArrangedSubview:hdrTop];

    UIStackView *btnRow = mkHStack(8);
    SDVAppleButton *probeBtn = mkIOSButton(SDVL(@"Test LAN Permission", @"Kiểm tra quyền LAN"), @"antenna.radiowaves.left.and.right", kTintBlue, UIColor.whiteColor, 13, UIEdgeInsetsMake(9, 12, 9, 12));
    [probeBtn addTarget:self action:@selector(runLanProbe) forControlEvents:UIControlEventTouchUpInside];
    SDVAppleButton *refBtn = mkIOSButton(SDVL(@"Refresh IPs", @"Cập nhật IP"), @"arrow.clockwise", kBgCardSubtle, kInkPrimary, 13, UIEdgeInsetsMake(9, 12, 9, 12));
    [refBtn addTarget:self action:@selector(refreshCoopTab) forControlEvents:UIControlEventTouchUpInside];
    [btnRow addArrangedSubview:probeBtn];
    [btnRow addArrangedSubview:refBtn];
    [hdrBox addArrangedSubview:btnRow];
    [_pane addArrangedSubview:mkGroupedCard(hdrBox, UIEdgeInsetsMake(13, 14, 13, 14))];

    [_pane addArrangedSubview:mkSectionTitle(SDVL(@"Device IP Addresses", @"Địa chỉ IP thiết bị"))];
    if (!ifaces.count) {
        [_pane addArrangedSubview:mkGroupedCard(mkLabel(SDVL(@"No Wi-Fi or VPN IP detected. Connect to Wi-Fi or Tailscale/ZeroTier and tap Refresh.", @"Chưa thấy IP Wi-Fi / VPN. Hãy kết nối Wi-Fi hoặc Tailscale / ZeroTier rồi bấm Cập nhật IP."), 13, UIFontWeightRegular, kInkSecondary), UIEdgeInsetsMake(12, 14, 12, 14))];
    } else {
        NSMutableArray<UIView *> *ipRows = [NSMutableArray array];
        for (NSDictionary *info in ifaces) {
            UIStackView *row = mkHStack(10);
            UIStackView *left = mkVStack(1);
            UILabel *ipLbl = mkLabel(info[@"ip"], 16, UIFontWeightSemibold, kInkPrimary);
            ipLbl.font = iosMonoDigits(16, UIFontWeightSemibold);
            [left addArrangedSubview:ipLbl];
            [left addArrangedSubview:mkLabel([NSString stringWithFormat:@"%@  (%@)", info[@"kind"], info[@"iface"]], 12, UIFontWeightRegular, kInkSecondary)];
            [row addArrangedSubview:left];
            [row addArrangedSubview:[UIView new]];
            SDVAppleButton *cp = mkIOSButton(SDVL(@"Copy IP", @"Chép IP"), @"doc.on.doc", [kTintBlue colorWithAlphaComponent:0.13], kTintBlue, 12.5, UIEdgeInsetsMake(7, 11, 7, 11));
            cp.accessibilityValue = info[@"ip"];
            [cp addTarget:self action:@selector(copyCoopIP:) forControlEvents:UIControlEventTouchUpInside];
            [row addArrangedSubview:cp];
            [ipRows addObject:row];
        }
        [_pane addArrangedSubview:mkGroupedRows(ipRows, 14)];
    }

    if (_root.path.length) {
        NSDictionary *mpInfo = sdvComputeCoopModpackInfo(_root.path);
        NSString *mpCode = mpInfo[@"code"] ?: @"#COOP-VANILLA";
        NSInteger mpCnt = [mpInfo[@"count"] integerValue];
        [_pane addArrangedSubview:mkSectionTitle(SDVL(@"Modpack Sync Fingerprint", @"Mã đồng bộ Mod Co-op"))];
        UIStackView *mpTop = mkHStack(8);
        [mpTop addArrangedSubview:mkAnimatedIconBadge(@"checkmark.seal.fill", kTintPurple, 30, SDVIconAnimSparkle)];
        UIStackView *mpTxt = mkVStack(1.5);
        UIStackView *mpCodeRow = mkHStack(4);
        UILabel *codeLbl = mkLabel(mpCode, 16, UIFontWeightBold, kTintPurple);
        codeLbl.font = iosMonoDigits(16, UIFontWeightBold);
        [mpCodeRow addArrangedSubview:codeLbl];
        [mpCodeRow addArrangedSubview:mkFeatureInfoButton(
            SDVL(@"Co-op Modpack Fingerprint", @"Mã đồng bộ #COOP"),
            SDVL(@"Compare this #COOP code between Host and Guest before joining. Identical codes guarantee 100% matching gameplay mods (device-local touch mods are ignored).",
                 @"So sánh mã #COOP giữa máy Host và máy Tham gia: trùng mã nghĩa là khớp 100% phiên bản Mod gameplay (tự bỏ qua mod điều khiển riêng của máy)."),
            @"checkmark.seal.fill", kTintPurple)];
        [mpCodeRow addArrangedSubview:[UIView new]];
        [mpTxt addArrangedSubview:mpCodeRow];
        [mpTxt addArrangedSubview:mkLabel([NSString stringWithFormat:SDVL(@"%ld active gameplay mods", @"%ld Mod gameplay đang bật"), (long)mpCnt], 12, UIFontWeightRegular, kInkSecondary)];
        [mpTop addArrangedSubview:mpTxt];
        [mpTop addArrangedSubview:[UIView new]];
        SDVAppleButton *cpMp = mkIOSButton(SDVL(@"Copy", @"Chép"), @"doc.on.doc.fill", [kTintPurple colorWithAlphaComponent:0.15], kTintPurple, 12.5, UIEdgeInsetsMake(8, 11, 8, 11));
        cpMp.accessibilityValue = mpInfo[@"copyText"];
        [cpMp setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
        [cpMp addTarget:self action:@selector(copyCoopModpackTapped:) forControlEvents:UIControlEventTouchUpInside];
        [mpTop addArrangedSubview:cpMp];
        [_pane addArrangedSubview:mkGroupedCard(mpTop, UIEdgeInsetsMake(12, 14, 12, 14))];
    }

    [_pane addArrangedSubview:[self makeDiscordHeroCardWithSubtitle:SDVL(@"Find Co-op lobbies over LAN / Tailscale / ZeroTier & share synced modpacks on Discord.", @"Tìm bạn chơi Co-op qua LAN / Tailscale / ZeroTier & chia sẻ bộ Mod đồng bộ trên Discord.")]];
}

-(void)refreshCoopTab {
    _message = SDVL(@"Updated network IP list.", @"Đã cập nhật danh sách IP mạng.");
    _messageIsError = NO;
    [self renderAll:NO];
}

-(void)copyCoopIP:(UIButton *)btn {
    NSString *ip = btn.accessibilityValue;
    if (!ip.length) return;
    UIPasteboard.generalPasteboard.string = ip;
    [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeSuccess];
    _message = [NSString stringWithFormat:SDVL(@"Copied IP %@ (UDP 24642).", @"Đã sao chép IP %@ (cổng UDP 24642)."), ip];
    _messageIsError = NO;
    [self renderAll:NO];
}

-(void)copyCoopModpackTapped:(UIButton *)btn {
    NSString *txt = btn.accessibilityValue;
    if (!txt.length) return;
    UIPasteboard.generalPasteboard.string = txt;
    [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeSuccess];
    _message = SDVL(@"Copied #COOP fingerprint & mod list.", @"Đã sao chép Mã đồng bộ #COOP kèm danh sách Mod!");
    _messageIsError = NO;
    [self renderAll:NO];
}

-(void)runLanProbe {
    NSString *res = sdvProbeLocalNetwork();
    _message = res;
    _messageIsError = [res containsString:@"blocked"] || [res containsString:@"chặn"] || [res containsString:@"error"] || [res containsString:@"Lỗi"];
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleMedium] impactOccurred];
    [self renderAll:NO];
}

-(UIView *)mkCreditRow:(NSString *)role name:(NSString *)name detail:(NSString *)detail url:(NSString *)urlStr urlLabel:(NSString *)urlLabel {
    UIStackView *row = mkHStack(10);
    UIStackView *left = mkVStack(2);
    [left addArrangedSubview:mkLabel(role, 10.5, UIFontWeightSemibold, kTintBlue)];
    [left addArrangedSubview:mkLabel(name, 14, UIFontWeightSemibold, kInkPrimary)];
    if (detail.length) [left addArrangedSubview:mkLabel(detail, 12, UIFontWeightRegular, kInkSecondary)];
    [row addArrangedSubview:left];
    if (urlStr.length) {
        [row addArrangedSubview:[UIView new]];
        SDVAppleButton *btn = mkIOSButton(urlLabel ?: SDVL(@"Open", @"Mở"), @"arrow.up.right", [kTintBlue colorWithAlphaComponent:0.12], kTintBlue, 12, UIEdgeInsetsMake(6, 10, 6, 10));
        btn.accessibilityValue = urlStr;
        [btn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
        [btn addTarget:self action:@selector(openExternalLink:) forControlEvents:UIControlEventTouchUpInside];
        [row addArrangedSubview:btn];
    }
    return row;
}

// ============================================================
// TAB 8: CONSOLE LOG REALTIME (SMAPI / ENGINE / BOOT)
// ============================================================
-(NSString *)consoleLogFilePath {
    NSString *docs = _root.path ?: [fm() URLsForDirectory:NSDocumentDirectory inDomains:NSUserDomainMask].firstObject.path;
    if (!docs.length) return nil;
    NSString *errDir = join(docs, @"ErrorLogs");
    if (_consoleSource == 1) return join(errDir, @"engine-latest.log");
    if (_consoleSource == 2) return join(errDir, @"launcher-boot.log");
    if (_consoleSource == 3) return join(errDir, @"jit-status.log");
    return join(errDir, @"SMAPI-latest.txt");
}

-(NSString *)readTailOfFile:(NSString *)path maxBytes:(NSUInteger)maxBytes totalSize:(long long *)outTotal {
    if (outTotal) *outTotal = 0;
    if (!path.length) return @"";
    int fd = open(path.fileSystemRepresentation, O_RDONLY);
    if (fd < 0) return @"";
    struct stat st;
    if (fstat(fd, &st) != 0 || st.st_size <= 0) {
        close(fd);
        return @"";
    }
    long long fsz = (long long)st.st_size;
    if (outTotal) *outTotal = fsz;
    off_t startOff = (fsz > (long long)maxBytes) ? (off_t)(fsz - (long long)maxBytes) : 0;
    if (startOff > 0) lseek(fd, startOff, SEEK_SET);
    size_t toRead = (size_t)(fsz - (long long)startOff);
    NSMutableData *buf = [NSMutableData dataWithLength:toRead];
    ssize_t n = read(fd, buf.mutableBytes, toRead);
    close(fd);
    if (n <= 0) return @"";
    buf.length = (NSUInteger)n;
    NSString *txt = sdvDecodeUtf8Slice(buf, startOff > 0, NO);
    if (startOff > 0) {
        NSRange nl = [txt rangeOfString:@"\n"];
        if (nl.location != NSNotFound && nl.location + 1 < txt.length) {
            txt = [txt substringFromIndex:nl.location + 1];
        }
    }
    return txt;
}

-(void)refreshConsoleLogForce:(BOOL)force {
    if (!_consoleTextView) return;
    if (_consolePaused && !force) return;

    NSString *path = [self consoleLogFilePath];
    struct stat st;
    BOOL exists = (path.length && stat(path.fileSystemRepresentation, &st) == 0);
    if (!exists) {
        _consoleLastSize = -1;
        _consoleLastMtime = 0;
        _consoleRawCache = @"";
        _consoleMetaLbl.text = SDVL(@"No log file yet — waiting for SMAPI or game launch.", @"Chưa có tệp log — đợi SMAPI hoặc game khởi chạy.");
        _consoleTextView.attributedText = [[NSAttributedString alloc] initWithString:SDVL(@"(No log output yet)", @"(Chưa có dữ liệu log)")
            attributes:@{
                NSFontAttributeName: [UIFont monospacedSystemFontOfSize:11.0 weight:UIFontWeightRegular],
                NSForegroundColorAttributeName: rgb(0x94A3B8)
            }];
        return;
    }

    if (!force && (long long)st.st_size == _consoleLastSize && st.st_mtime == _consoleLastMtime) {
        return;
    }
    _consoleLastSize = (long long)st.st_size;
    _consoleLastMtime = st.st_mtime;

    long long totalBytes = 0;
    NSString *raw = [self readTailOfFile:path maxBytes:64 * 1024 totalSize:&totalBytes];
    NSArray<NSString *> *lines = [raw componentsSeparatedByCharactersInSet:NSCharacterSet.newlineCharacterSet];

    UIFont *monoFont = [UIFont fontWithName:@"Menlo-Regular" size:10.5]
        ?: [UIFont monospacedSystemFontOfSize:10.5 weight:UIFontWeightRegular];
    UIFont *monoBold = [UIFont fontWithName:@"Menlo-Bold" size:10.5]
        ?: [UIFont monospacedSystemFontOfSize:10.5 weight:UIFontWeightSemibold];

    NSMutableAttributedString *attr = [NSMutableAttributedString new];
    NSMutableString *plainOut = [NSMutableString new];
    NSInteger shown = 0, errCnt = 0, warnCnt = 0;

    for (NSString *line in lines) {
        if (!line.length) continue;
        BOOL isErr = ([line containsString:@" ERROR "] || [line containsString:@"[ERROR]"] || [line containsString:@"[ERR]"] ||
                      [line containsString:@" ALERT "] || [line containsString:@"Exception"] || [line containsString:@"FATAL"]);
        BOOL isWarn = !isErr && ([line containsString:@" WARN "] || [line containsString:@"[WARN]"] || [line containsString:@"WARNING"]);
        BOOL isTrace = !isErr && !isWarn && ([line containsString:@" TRACE "] || [line containsString:@" DEBUG "] || [line containsString:@"[DEBUG]"]);

        if (isErr) errCnt++;
        else if (isWarn) warnCnt++;

        if (_consoleFilter == 1 && !isErr && !isWarn) continue;
        if (_consoleFilter == 2 && isTrace) continue;

        UIColor *col = rgb(0xE2E8F0);
        UIFont *fnt = monoFont;
        if (isErr) { col = rgb(0xFF6B6B); fnt = monoBold; }
        else if (isWarn) { col = rgb(0xFFD166); fnt = monoBold; }
        else if (isTrace) { col = rgb(0x8899AC); }
        else if ([line containsString:@"Loaded "] || [line containsString:@"LIVE INTERCEPT"] || [line containsString:@"Successfully"]) {
            col = rgb(0x6EE7B7);
        }

        NSString *ln = [line stringByAppendingString:@"\n"];
        [plainOut appendString:ln];
        [attr appendAttributedString:[[NSAttributedString alloc] initWithString:ln attributes:@{
            NSFontAttributeName: fnt,
            NSForegroundColorAttributeName: col
        }]];
        shown++;
    }

    _consoleRawCache = plainOut;
    if (shown == 0) {
        _consoleTextView.attributedText = [[NSAttributedString alloc] initWithString:SDVL(@"(No lines match current filter)", @"(Không có dòng log nào khớp bộ lọc)")
            attributes:@{ NSFontAttributeName: monoFont, NSForegroundColorAttributeName: rgb(0x94A3B8) }];
    } else {
        _consoleTextView.attributedText = attr;
    }

    NSString *fname = path.lastPathComponent ?: @"log";
    _consoleMetaLbl.text = [NSString stringWithFormat:SDVL(@"%@ · %.1f KB · %ld lines · %ld err · %ld warn%@", @"%@ · %.1f KB · %ld dòng · %ld lỗi · %ld cảnh báo%@"),
        fname, (double)totalBytes / 1024.0, (long)shown, (long)errCnt, (long)warnCnt,
        _consolePaused ? SDVL(@" · PAUSED", @" · TẠM DỪNG") : @" · LIVE 1s"];

    if (_consoleAutoScroll && _consoleTextView.attributedText.length > 0) {
        NSRange endRange = NSMakeRange(_consoleTextView.attributedText.length - 1, 1);
        [_consoleTextView scrollRangeToVisible:endRange];
    }
}

-(void)consoleSourceChanged:(UISegmentedControl *)seg {
    _consoleSource = seg.selectedSegmentIndex;
    _consoleLastSize = -1;
    [self refreshConsoleLogForce:YES];
}

-(void)consoleFilterChanged:(UISegmentedControl *)seg {
    _consoleFilter = seg.selectedSegmentIndex;
    _consoleLastSize = -1;
    [self refreshConsoleLogForce:YES];
}

-(void)consoleTogglePause {
    _consolePaused = !_consolePaused;
    [_consoleLiveBtn setTitle:_consolePaused ? SDVL(@"Resume", @"Tiếp tục") : @"LIVE" forState:UIControlStateNormal];
    _consoleLiveBtn.backgroundColor = _consolePaused ? kBgCardSubtle : [kTintGreen colorWithAlphaComponent:0.18];
    [_consoleLiveBtn setTitleColor:_consolePaused ? kInkPrimary : kTintGreen forState:UIControlStateNormal];
    if (_consoleLiveDot) {
        _consoleLiveDot.backgroundColor = _consolePaused ? kTintOrange : kTintGreen;
        if (_consolePaused) [_consoleLiveDot.layer removeAnimationForKey:@"sdvPulseDot"];
        else if (!UIAccessibilityIsReduceMotionEnabled() && !NSProcessInfo.processInfo.lowPowerModeEnabled) {
            CAKeyframeAnimation *op = [CAKeyframeAnimation animationWithKeyPath:@"opacity"];
            op.values = @[@(1.0), @(0.32), @(1.0)];
            op.duration = 1.6;
            op.repeatCount = HUGE_VALF;
            op.removedOnCompletion = NO;
            [_consoleLiveDot.layer addAnimation:op forKey:@"sdvPulseDot"];
        }
    }
    if (!_consolePaused) {
        _consoleLastSize = -1;
        [self refreshConsoleLogForce:YES];
    } else {
        [self refreshConsoleLogForce:NO];
    }
}

-(void)consoleToggleAutoScroll {
    _consoleAutoScroll = !_consoleAutoScroll;
    _consoleScrollBtn.backgroundColor = _consoleAutoScroll ? [kTintBlue colorWithAlphaComponent:0.16] : kBgCardSubtle;
    [_consoleScrollBtn setTitleColor:_consoleAutoScroll ? kTintBlue : kInkSecondary forState:UIControlStateNormal];
    if (_consoleAutoScroll && _consoleTextView.attributedText.length > 0) {
        [_consoleTextView scrollRangeToVisible:NSMakeRange(_consoleTextView.attributedText.length - 1, 1)];
    }
}

-(void)consoleRefreshNow {
    _consoleLastSize = -1;
    [self refreshConsoleLogForce:YES];
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
}

-(void)consoleCopyTapped {
    NSString *txt = _consoleRawCache.length ? _consoleRawCache : (_consoleTextView.text ?: @"");
    UIPasteboard.generalPasteboard.string = txt;
    [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeSuccess];
    _message = [NSString stringWithFormat:SDVL(@"Copied %lu characters of console log.", @"Đã sao chép %lu ký tự Console Log."), (unsigned long)txt.length];
    _messageIsError = NO;
    [self renderAll:NO];
}

-(void)renderConsoleLogTab {
    UIStackView *ctrlBox = mkVStack(8);

    BOOL isJitBuild = (getenv("GARDEN_JIT_BUILD") && getenv("GARDEN_JIT_BUILD")[0] == '1');
    NSArray<NSString *> *srcItems = isJitBuild
        ? @[@"SMAPI", @"Engine", @"Boot", @"JIT Log"]
        : @[@"SMAPI Log", @"Engine Log", @"Boot Log"];
    UISegmentedControl *srcSeg = [[UISegmentedControl alloc] initWithItems:srcItems];
    srcSeg.selectedSegmentIndex = MAX(0, MIN((NSInteger)srcItems.count - 1, _consoleSource));
    [srcSeg addTarget:self action:@selector(consoleSourceChanged:) forControlEvents:UIControlEventValueChanged];
    [ctrlBox addArrangedSubview:srcSeg];

    UISegmentedControl *fltSeg = [[UISegmentedControl alloc] initWithItems:@[
        SDVL(@"All", @"Tất cả"),
        SDVL(@"Errors & Warnings", @"Lỗi & Cảnh báo"),
        SDVL(@"Hide TRACE", @"Bỏ TRACE")
    ]];
    fltSeg.selectedSegmentIndex = MAX(0, MIN(2, _consoleFilter));
    [fltSeg addTarget:self action:@selector(consoleFilterChanged:) forControlEvents:UIControlEventValueChanged];
    [ctrlBox addArrangedSubview:fltSeg];

    UIStackView *btnRow = mkHStack(8);
    _consoleLiveBtn = mkIOSButton(_consolePaused ? SDVL(@"Resume", @"Tiếp tục") : @"LIVE", @"dot.radiowaves.left.and.right",
        _consolePaused ? kBgCardSubtle : [kTintGreen colorWithAlphaComponent:0.18],
        _consolePaused ? kInkPrimary : kTintGreen, 12.0, UIEdgeInsetsMake(6, 10, 6, 10));
    [_consoleLiveBtn addTarget:self action:@selector(consoleTogglePause) forControlEvents:UIControlEventTouchUpInside];

    _consoleScrollBtn = mkIOSButton(SDVL(@"Auto-Scroll", @"Tự cuộn"), @"arrow.down.to.line",
        _consoleAutoScroll ? [kTintBlue colorWithAlphaComponent:0.16] : kBgCardSubtle,
        _consoleAutoScroll ? kTintBlue : kInkSecondary, 12.0, UIEdgeInsetsMake(6, 10, 6, 10));
    [_consoleScrollBtn addTarget:self action:@selector(consoleToggleAutoScroll) forControlEvents:UIControlEventTouchUpInside];

    SDVAppleButton *refBtn = mkIOSButton(SDVL(@"Refresh", @"Làm mới"), @"arrow.clockwise", kBgCardSubtle, kInkPrimary, 12.0, UIEdgeInsetsMake(6, 10, 6, 10));
    [refBtn addTarget:self action:@selector(consoleRefreshNow) forControlEvents:UIControlEventTouchUpInside];

    SDVAppleButton *cpBtn = mkIOSButton(SDVL(@"Copy", @"Sao chép"), @"doc.on.doc", kTintBlue, UIColor.whiteColor, 12.0, UIEdgeInsetsMake(6, 10, 6, 10));
    [cpBtn addTarget:self action:@selector(consoleCopyTapped) forControlEvents:UIControlEventTouchUpInside];

    [btnRow addArrangedSubview:_consoleLiveBtn];
    [btnRow addArrangedSubview:_consoleScrollBtn];
    [btnRow addArrangedSubview:refBtn];
    [btnRow addArrangedSubview:[UIView new]];
    [btnRow addArrangedSubview:cpBtn];
    [ctrlBox addArrangedSubview:btnRow];

    UIStackView *metaRow = mkHStack(7);
    _consoleLiveDot = mkLivePulseDot(_consolePaused ? kTintOrange : kTintGreen, 8.0, !_consolePaused);
    _consoleMetaLbl = mkLabel(SDVL(@"Reading live logs…", @"Đang đọc log realtime…"), 11.5, UIFontWeightMedium, kInkSecondary);
    [metaRow addArrangedSubview:_consoleLiveDot];
    [metaRow addArrangedSubview:_consoleMetaLbl];
    [ctrlBox addArrangedSubview:metaRow];

    [_pane addArrangedSubview:mkGroupedCard(ctrlBox, UIEdgeInsetsMake(10, 12, 10, 12))];

    UITextView *tv = [UITextView new];
    tv.editable = NO;
    tv.selectable = YES;
    tv.backgroundColor = rgb(0x0B101A);
    tv.layer.cornerRadius = 12;
    tv.layer.cornerCurve = kCACornerCurveContinuous;
    tv.layer.borderWidth = 1.0;
    tv.layer.borderColor = rgb(0x233044).CGColor;
    tv.textContainerInset = UIEdgeInsetsMake(10, 10, 10, 10);
    tv.indicatorStyle = UIScrollViewIndicatorStyleWhite;
    tv.translatesAutoresizingMaskIntoConstraints = NO;
    CGFloat availH = self.view.bounds.size.height > 160.0 ? self.view.bounds.size.height : 420.0;
    CGFloat tvH = MAX(220.0, MIN(480.0, availH * 0.56));
    [tv.heightAnchor constraintEqualToConstant:tvH].active = YES;
    _consoleTextView = tv;
    [_pane addArrangedSubview:tv];

    _consoleLastSize = -1;
    _consoleLastMtime = 0;
    [self refreshConsoleLogForce:YES];

    __weak typeof(self) weakSelf = self;
    _consoleTimer = [NSTimer scheduledTimerWithTimeInterval:1.0 repeats:YES block:^(NSTimer *t) {
        (void)t;
        [weakSelf refreshConsoleLogForce:NO];
    }];
}

// ============================================================
// TAB 9: SUPPORT & DONATE (VietQR Offline + Ko-fi · Full-Width Spacious Rows)
// ============================================================
-(void)renderDonateTab {
    if (!_cachedDonateQR) {
        _cachedDonateQR = sdvGenerateCrispQRImage(kSDVVietQRPayload, 420.0);
    }

    // Compact Warm Hero Strip
    UIStackView *hdrRow = mkHStack(10);
    [hdrRow addArrangedSubview:mkAnimatedIconBadge(@"heart.circle.fill", rgb(0xF43F5E), 34, SDVIconAnimPulse)];
    UIStackView *hdrTxt = mkVStack(1.5);
    [hdrTxt addArrangedSubview:mkLabel(SDVL(@"Fuel Future Garden Launcher Updates", @"Tiếp lửa phát triển Garden Launcher"), 14.5, UIFontWeightBold, kInkPrimary)];
    [hdrTxt addArrangedSubview:mkLabel(SDVL(@"100% free & open-source · Donations are optional and deeply appreciated!", @"100% miễn phí & mã nguồn mở · Mọi ly cà phê đều là động lực lớn để ra bản cập nhật mới!"), 11.5, UIFontWeightRegular, kInkSecondary)];
    [hdrRow addArrangedSubview:hdrTxt];
    [hdrRow addArrangedSubview:[UIView new]];
    [hdrRow addArrangedSubview:mkBadgePill(@"0% Ads", [kTintGreen colorWithAlphaComponent:0.16], kTintGreen, 11.0)];
    [_pane addArrangedSubview:mkGroupedCard(hdrRow, UIEdgeInsetsMake(10, 14, 10, 14))];

    // =========================================================================
    // ROW 1: INTERNATIONAL · KO-FI (FULL-WIDTH CARD · BUY A COFFEE + ABIGAIL)
    // =========================================================================
    UIStackView *kfStack = mkVStack(10.0);
    UIStackView *kfTop = mkHStack(6.0);
    [kfTop addArrangedSubview:mkBadgePill(SDVL(@"International · Ko-fi", @"Quốc tế · Ko-fi"), [kTintPurple colorWithAlphaComponent:0.18], kTintPurple, 11.5)];
    [kfTop addArrangedSubview:[UIView new]];
    [kfTop addArrangedSubview:mkBadgePill(SDVL(@"0% Platform Fee", @"0% Phí nền tảng"), rgba(0xEC4899, 0.16), rgb(0xF472B6), 11.0)];
    [kfStack addArrangedSubview:kfTop];

    UIStackView *kfBody = mkHStack(12.0);
    kfBody.alignment = UIStackViewAlignmentCenter;

    // Left: Wide Glowing Shimmer "Buy me a Coffee" Banner + Action Buttons
    UIStackView *kfLeft = mkVStack(10.0);

    SDVKofiBannerButton *coffeeBar = [SDVKofiBannerButton buttonWithType:UIButtonTypeCustom];
    coffeeBar.translatesAutoresizingMaskIntoConstraints = NO;
    [coffeeBar.heightAnchor constraintEqualToConstant:74.0].active = YES;
    [coffeeBar addTarget:self action:@selector(donateOpenKofiTapped) forControlEvents:UIControlEventTouchUpInside];

    UIStackView *cbRow = mkHStack(12.0);
    cbRow.userInteractionEnabled = NO;
    cbRow.alignment = UIStackViewAlignmentCenter;
    [cbRow addArrangedSubview:mkAnimatedIconBadge(@"cup.and.saucer.fill", [UIColor colorWithWhite:1.0 alpha:0.24], 38.0, SDVIconAnimWiggle)];

    UIStackView *cbTxt = mkVStack(2.0);
    UILabel *cbTitle = mkLabel(SDVL(@"Buy me a Coffee", @"Mời ly Cà phê"), 16.5, UIFontWeightHeavy, UIColor.whiteColor);
    cbTitle.numberOfLines = 1;
    [cbTxt addArrangedSubview:cbTitle];

    UILabel *cbSub = mkLabel(@"ko-fi.com/gardenlc · PayPal · Card · Apple Pay", 11.8, UIFontWeightSemibold, [UIColor colorWithWhite:1.0 alpha:0.90]);
    cbSub.numberOfLines = 1;
    cbSub.adjustsFontSizeToFitWidth = YES;
    cbSub.minimumScaleFactor = 0.78;
    [cbTxt addArrangedSubview:cbSub];
    [cbRow addArrangedSubview:cbTxt];

    UIImageView *cbArrow = [[UIImageView alloc] initWithImage:sfIcon(@"arrow.up.right.circle.fill", 20.0, UIImageSymbolWeightSemibold)];
    cbArrow.tintColor = [UIColor colorWithWhite:1.0 alpha:0.90];
    [cbArrow setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
    [cbRow addArrangedSubview:cbArrow];

    [coffeeBar addSubview:cbRow];
    pinInsets(cbRow, coffeeBar, UIEdgeInsetsMake(10.0, 14.0, 10.0, 14.0));
    [kfLeft addArrangedSubview:coffeeBar];

    UIStackView *kfActs = mkHStack(8.0);
    kfActs.distribution = UIStackViewDistributionFillEqually;
    SDVAppleButton *openKfBtn = mkIOSButton(SDVL(@"Open Ko-fi", @"Mở Ko-fi"), @"safari.fill", rgb(0x9333EA), UIColor.whiteColor, 12.5, UIEdgeInsetsMake(9, 10, 9, 10));
    [openKfBtn addTarget:self action:@selector(donateOpenKofiTapped) forControlEvents:UIControlEventTouchUpInside];
    SDVAppleButton *cpKfBtn = mkIOSButton(SDVL(@"Copy Link", @"Chép Link"), @"link", [kTintPurple colorWithAlphaComponent:0.18], kTintPurple, 12.5, UIEdgeInsetsMake(9, 10, 9, 10));
    [cpKfBtn addTarget:self action:@selector(donateCopyKofiTapped) forControlEvents:UIControlEventTouchUpInside];
    [kfActs addArrangedSubview:openKfBtn];
    [kfActs addArrangedSubview:cpKfBtn];
    [kfLeft addArrangedSubview:kfActs];

    [kfBody addArrangedSubview:kfLeft];

    // Right: Pure OhoDavi Abigail Portrait Box (120x120pt, uncropped, zero hands)
    UIImage *abiImg = sdvLoadDonateFrameworkImage(@"donate_abigail.png");
    if (abiImg) {
        UIView *abiFrame = [UIView new];
        abiFrame.backgroundColor = rgba(0xA855F7, 0.14);
        abiFrame.layer.cornerRadius = 14.0;
        abiFrame.layer.cornerCurve = kCACornerCurveContinuous;
        abiFrame.layer.borderWidth = 1.0;
        abiFrame.layer.borderColor = rgba(0xA855F7, 0.44).CGColor;
        abiFrame.clipsToBounds = YES;
        abiFrame.translatesAutoresizingMaskIntoConstraints = NO;
        [abiFrame.widthAnchor constraintEqualToConstant:120.0].active = YES;
        [abiFrame.heightAnchor constraintEqualToConstant:120.0].active = YES;

        UIImageView *aIv = [[UIImageView alloc] initWithImage:abiImg];
        aIv.contentMode = UIViewContentModeScaleAspectFit;
        aIv.layer.magnificationFilter = kCAFilterNearest;
        [abiFrame addSubview:aIv];
        pinInsets(aIv, abiFrame, UIEdgeInsetsMake(4.0, 2.0, 0.0, 2.0));
        [kfBody addArrangedSubview:abiFrame];
    }

    [kfStack addArrangedSubview:kfBody];

    UIView *kfCard = mkGroupedCard(kfStack, UIEdgeInsetsMake(12, 14, 12, 14));
    kfCard.layer.borderColor = rgba(0xA855F7, 0.45).CGColor;
    kfCard.layer.borderWidth = 1.0;
    [_pane addArrangedSubview:kfCard];

    // =========================================================================
    // ROW 2: VIETNAM · VIETQR (FULL-WIDTH CARD · HALEY PORTRAIT + QR + DETAILS)
    // =========================================================================
    UIStackView *vnStack = mkVStack(10.0);
    UIStackView *vnTop = mkHStack(6.0);
    [vnTop addArrangedSubview:mkBadgePill(SDVL(@"Vietnam · VietQR", @"Việt Nam · VietQR"), rgba(0xF59E0B, 0.18), rgb(0xF59E0B), 11.5)];
    [vnTop addArrangedSubview:[UIView new]];
    [vnTop addArrangedSubview:mkBadgePill(@"NAPAS 24/7", [kTintBlue colorWithAlphaComponent:0.16], kTintBlue, 11.0)];
    [vnStack addArrangedSubview:vnTop];

    UIStackView *vnBody = mkHStack(12.0);
    vnBody.alignment = UIStackViewAlignmentCenter;

    // Left: Pure OhoDavi Haley Portrait Box (120x120pt, uncropped, zero hands)
    UIImage *haleyImg = sdvLoadDonateFrameworkImage(@"donate_haley.png");
    if (haleyImg) {
        UIView *haleyFrame = [UIView new];
        haleyFrame.backgroundColor = rgba(0xF59E0B, 0.13);
        haleyFrame.layer.cornerRadius = 14.0;
        haleyFrame.layer.cornerCurve = kCACornerCurveContinuous;
        haleyFrame.layer.borderWidth = 1.0;
        haleyFrame.layer.borderColor = rgba(0xF59E0B, 0.42).CGColor;
        haleyFrame.clipsToBounds = YES;
        haleyFrame.translatesAutoresizingMaskIntoConstraints = NO;
        [haleyFrame.widthAnchor constraintEqualToConstant:120.0].active = YES;
        [haleyFrame.heightAnchor constraintEqualToConstant:120.0].active = YES;

        UIImageView *hIv = [[UIImageView alloc] initWithImage:haleyImg];
        hIv.contentMode = UIViewContentModeScaleAspectFit;
        hIv.layer.magnificationFilter = kCAFilterNearest;
        [haleyFrame addSubview:hIv];
        pinInsets(hIv, haleyFrame, UIEdgeInsetsMake(4.0, 2.0, 0.0, 2.0));
        [vnBody addArrangedSubview:haleyFrame];
    }

    // Middle: Crisp White VietQR Box (120x120pt, tap to zoom)
    UIButton *qrBoardBtn = [UIButton buttonWithType:UIButtonTypeCustom];
    qrBoardBtn.backgroundColor = UIColor.whiteColor;
    qrBoardBtn.layer.cornerRadius = 14.0;
    qrBoardBtn.layer.cornerCurve = kCACornerCurveContinuous;
    qrBoardBtn.layer.borderWidth = 1.5;
    qrBoardBtn.layer.borderColor = rgba(0xE2B45A, 0.85).CGColor;
    qrBoardBtn.layer.shadowColor = rgb(0xF59E0B).CGColor;
    qrBoardBtn.layer.shadowOpacity = 0.18;
    qrBoardBtn.layer.shadowRadius = 8.0;
    qrBoardBtn.layer.shadowOffset = CGSizeMake(0, 2);
    qrBoardBtn.translatesAutoresizingMaskIntoConstraints = NO;
    [qrBoardBtn.widthAnchor constraintEqualToConstant:120.0].active = YES;
    [qrBoardBtn.heightAnchor constraintEqualToConstant:120.0].active = YES;
    [qrBoardBtn addTarget:self action:@selector(donateZoomQRTapped) forControlEvents:UIControlEventTouchUpInside];

    UIImageView *qrIv = [[UIImageView alloc] initWithImage:_cachedDonateQR];
    qrIv.contentMode = UIViewContentModeScaleAspectFit;
    qrIv.layer.magnificationFilter = kCAFilterNearest;
    qrIv.userInteractionEnabled = NO;
    [qrBoardBtn addSubview:qrIv];
    pinInsets(qrIv, qrBoardBtn, UIEdgeInsetsMake(8.0, 8.0, 8.0, 8.0));
    [vnBody addArrangedSubview:qrBoardBtn];

    // Right: Spacious Bank Details + Action Buttons
    UIStackView *vnInfo = mkVStack(8.0);
    UIStackView *vnTxt = mkVStack(2.0);
    UILabel *bankLbl = mkLabel(kSDVVietQRBank, 16.0, UIFontWeightBold, kInkPrimary);
    bankLbl.numberOfLines = 1;
    [vnTxt addArrangedSubview:bankLbl];

    UILabel *stkLbl = mkLabel(kSDVVietQRAccount, 19.0, UIFontWeightHeavy, kTintBlue);
    stkLbl.font = iosMonoDigits(19.0, UIFontWeightHeavy);
    stkLbl.numberOfLines = 1;
    [vnTxt addArrangedSubview:stkLbl];

    UILabel *vnSub = mkLabel(SDVL(@"Scan with any VN bank app · Tap QR to zoom", @"Quét bằng mọi app ngân hàng VN · Chạm QR phóng to"), 11.5, UIFontWeightRegular, kInkSecondary);
    vnSub.numberOfLines = 2;
    [vnTxt addArrangedSubview:vnSub];
    [vnInfo addArrangedSubview:vnTxt];

    UIStackView *vnActs = mkHStack(8.0);
    vnActs.distribution = UIStackViewDistributionFillEqually;
    SDVAppleButton *cpAcctBtn = mkIOSButton(SDVL(@"Copy STK", @"Chép STK"), @"doc.on.doc.fill", [kTintBlue colorWithAlphaComponent:0.16], kTintBlue, 12.5, UIEdgeInsetsMake(9, 10, 9, 10));
    [cpAcctBtn addTarget:self action:@selector(donateCopyAccountTapped) forControlEvents:UIControlEventTouchUpInside];
    SDVAppleButton *svQrBtn = mkIOSButton(SDVL(@"Save QR", @"Lưu QR"), @"square.and.arrow.down.fill", kTintBlue, UIColor.whiteColor, 12.5, UIEdgeInsetsMake(9, 10, 9, 10));
    [svQrBtn addTarget:self action:@selector(donateSaveQRTapped:) forControlEvents:UIControlEventTouchUpInside];
    [vnActs addArrangedSubview:cpAcctBtn];
    [vnActs addArrangedSubview:svQrBtn];
    [vnInfo addArrangedSubview:vnActs];

    [vnBody addArrangedSubview:vnInfo];
    [vnStack addArrangedSubview:vnBody];

    UIView *vnCard = mkGroupedCard(vnStack, UIEdgeInsetsMake(12, 14, 12, 14));
    vnCard.layer.borderColor = rgba(0xF59E0B, 0.45).CGColor;
    vnCard.layer.borderWidth = 1.0;
    [_pane addArrangedSubview:vnCard];
}

-(void)switchToDonateTab {
    _tab = 9;
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    SDVAnimatedIconBadge *b = _sidebarBadges[@9];
    if (b) [b playTapBounce];
    [self renderAll:YES];
    [_scroll setContentOffset:CGPointZero animated:NO];
}

-(void)donateCopyAccountTapped {
    UIPasteboard.generalPasteboard.string = kSDVVietQRAccount;
    [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeSuccess];
    _message = [NSString stringWithFormat:SDVL(@"Copied %@ account number: %@", @"Đã sao chép STK %@: %@"), kSDVVietQRBank, kSDVVietQRAccount];
    _messageIsError = NO;
    [self renderAll:NO];
}

-(void)donateSaveQRTapped:(UIButton *)sender {
    (void)sender;
    UIImage *card = sdvRenderSaveableVietQRCard() ?: _cachedDonateQR;
    if (!card) return;
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleMedium] impactOccurred];
    UIImageWriteToSavedPhotosAlbum(card, self, @selector(sdvOnSavedQRImage:didFinishSavingWithError:contextInfo:), NULL);
}

-(void)sdvOnSavedQRImage:(UIImage *)image didFinishSavingWithError:(NSError *)error contextInfo:(void *)contextInfo {
    (void)contextInfo;
    if (!error) {
        [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeSuccess];
        _message = SDVL(@"Saved VietQR card to your Photos Library!", @"Đã lưu ảnh VietQR vào Thư viện Ảnh!");
        _messageIsError = NO;
        [self renderAll:NO];
    } else if (image) {
        // Fallback to iOS Share Sheet if user denied direct Photos Add permission
        UIActivityViewController *av = [[UIActivityViewController alloc] initWithActivityItems:@[image] applicationActivities:nil];
        if (av.popoverPresentationController) {
            av.popoverPresentationController.sourceView = self.view;
            av.popoverPresentationController.sourceRect = CGRectMake(CGRectGetMidX(self.view.bounds), CGRectGetMidY(self.view.bounds), 1, 1);
        }
        [self presentViewController:av animated:YES completion:nil];
    }
}

-(void)donateZoomQRTapped {
    if (!_cachedDonateQR) _cachedDonateQR = sdvGenerateCrispQRImage(kSDVVietQRPayload, 420.0);
    if (!_cachedDonateQR || self.presentedViewController) return;
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    SDVQRZoomViewController *zvc = [SDVQRZoomViewController new];
    zvc.qrImage = _cachedDonateQR;
    zvc.modalPresentationStyle = UIModalPresentationOverFullScreen;
    zvc.modalTransitionStyle = UIModalTransitionStyleCrossDissolve;
    __weak typeof(self) weakSelf = self;
    __weak SDVQRZoomViewController *weakZvc = zvc;
    zvc.onCopyAcct = ^{
        [weakSelf donateCopyAccountTapped];
    };
    zvc.onSaveQR = ^(UIButton *btn) {
        (void)btn;
        [weakZvc dismissViewControllerAnimated:YES completion:^{
            [weakSelf donateSaveQRTapped:nil];
        }];
    };
    [self presentViewController:zvc animated:YES completion:nil];
}

-(void)donateOpenKofiTapped {
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleMedium] impactOccurred];
    NSURL *u = [NSURL URLWithString:kSDVKofiDonateURL];
    if (u) [UIApplication.sharedApplication openURL:u options:@{} completionHandler:nil];
}

-(void)donateCopyKofiTapped {
    UIPasteboard.generalPasteboard.string = kSDVKofiDonateURL;
    [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeSuccess];
    _message = SDVL(@"Copied Ko-fi link: https://ko-fi.com/gardenlc/", @"Đã sao chép link Ko-fi: https://ko-fi.com/gardenlc/");
    _messageIsError = NO;
    [self renderAll:NO];
}

// ============================================================
// TAB 7: ABOUT, UPDATES, LANGUAGE & CREDITS
// ============================================================
-(void)renderCreditTab {
    NSString *appNm = sdvAppDisplayName();
    NSString *effVer = sdvEffectiveAppVersion();
    NSDictionary *activeHp = sdvActiveHotPatchInfo();

    UIStackView *topRow = mkHStack(10);
    [topRow addArrangedSubview:mkAnimatedIconBadge(@"sparkles", kTintPink, 34, SDVIconAnimSparkle)];
    UIStackView *topTxt = mkVStack(1.5);
    [topTxt addArrangedSubview:mkLabel([NSString stringWithFormat:@"%@ v%@", appNm, effVer], 15.5, UIFontWeightSemibold, kInkPrimary)];
    BOOL isJitBuild = (getenv("GARDEN_JIT_BUILD") && getenv("GARDEN_JIT_BUILD")[0] == '1');
    BOOL isJitActive = (getenv("GARDEN_JIT_ACTIVE") && getenv("GARDEN_JIT_ACTIVE")[0] == '1');
    if (isJitBuild) {
        [topTxt addArrangedSubview:mkLabel(isJitActive
            ? @"iOS / iPadOS 16–27+ · SMAPI 4.5.2 · ⚡ ARM64 Mono JIT Active"
            : @"iOS / iPadOS 16–27+ · SMAPI 4.5.2 · JIT Build (Attach StikDebug)", 12, UIFontWeightSemibold,
            isJitActive ? kTintGreen : kTintOrange)];
    } else {
        [topTxt addArrangedSubview:mkLabel(@"iOS / iPadOS 14–27+ · SMAPI 4.5.2 · 0% JIT", 12, UIFontWeightRegular, kInkSecondary)];
    }
    SDVAppleButton *chkUpdBtn = mkIOSButton(SDVL(@"Check Updates", @"Kiểm tra cập nhật"), @"arrow.triangle.2.circlepath", [kTintBlue colorWithAlphaComponent:0.13], kTintBlue, 12.5, UIEdgeInsetsMake(7, 11, 7, 11));
    [chkUpdBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
    [chkUpdBtn addTarget:self action:@selector(manualCheckUpdateTapped) forControlEvents:UIControlEventTouchUpInside];
    [topRow addArrangedSubview:topTxt];
    [topRow addArrangedSubview:chkUpdBtn];

    // Quick Language & Quick Start row grouped cleanly with About header
    UIStackView *langRow = mkHStack(8);
    [langRow addArrangedSubview:mkAnimatedIconBadge(@"globe", kTintBlue, 28, SDVIconAnimPulse)];
    [langRow addArrangedSubview:mkLabel(SDVL(@"Launcher Language", @"Ngôn ngữ Launcher"), 13.5, UIFontWeightMedium, kInkPrimary)];
    [langRow addArrangedSubview:[UIView new]];
    UISegmentedControl *langSeg = [[UISegmentedControl alloc] initWithItems:@[@"English", @"Tiếng Việt"]];
    langSeg.selectedSegmentIndex = sdvIsVietnamese() ? 1 : 0;
    [langSeg setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
    [langSeg addTarget:self action:@selector(languageSegChanged:) forControlEvents:UIControlEventValueChanged];
    [langRow addArrangedSubview:langSeg];

    UIStackView *qsRow = mkHStack(8);
    [qsRow addArrangedSubview:mkAnimatedIconBadge(@"questionmark.circle.fill", kTintTeal, 28, SDVIconAnimBreathe)];
    [qsRow addArrangedSubview:mkLabel(SDVL(@"Quick Start & Gestures", @"Hướng dẫn nhanh & Cử chỉ"), 13.5, UIFontWeightMedium, kInkPrimary)];
    [qsRow addArrangedSubview:mkFeatureInfoButton(
        SDVL(@"Quick Start & Gestures", @"Hướng dẫn nhanh & Cử chỉ"),
        SDVL(@"• Open Mod Garden after loading completes: 3-finger double-tap.\n• Install Mods: Select .ZIP/.RAR/.7Z/.XNB or folders in the Install tab, then reopen the app.\n• Edit Touch Layout: Tap EDIT in-game or Edit Layout in Controls.\n• Tap any ⓘ icon across Mod Garden to inspect what a feature does.",
             @"• Mở Mod Garden sau khi tải xong: chạm 3 ngón tay × 2 lần.\n• Cài Mod: Chọn tệp .ZIP/.RAR/.7Z/.XNB hoặc thư mục ở tab Cài Mod, sau đó mở lại app.\n• Chỉnh nút: Bấm EDIT trong game hoặc Edit Layout ở tab Điều khiển.\n• Chạm vào biểu tượng ⓘ cạnh từng tính năng để xem giải thích chi tiết."),
        @"questionmark.circle.fill", kTintTeal)];
    [qsRow addArrangedSubview:[UIView new]];
    SDVAppleButton *bugBtn = mkIOSButton(SDVL(@"Bug Report", @"Báo lỗi"), @"ladybug.fill", [kTintRed colorWithAlphaComponent:0.13], kTintRed, 12, UIEdgeInsetsMake(6, 10, 6, 10));
    [bugBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
    [bugBtn addTarget:self action:@selector(openBugReportModal) forControlEvents:UIControlEventTouchUpInside];
    [qsRow addArrangedSubview:bugBtn];

    [_pane addArrangedSubview:mkGroupedRows(@[topRow, langRow, qsRow], 48)];

    if (activeHp) {
        NSString *hpSha = [activeHp[@"sha256"] isKindOfClass:NSString.class] ? activeHp[@"sha256"] : @"";
        NSString *shaShort = (hpSha.length >= 10) ? [hpSha substringToIndex:10] : hpSha;
        UIStackView *hpRow = mkHStack(10);
        [hpRow addArrangedSubview:mkAnimatedIconBadge(@"bolt.horizontal.circle.fill", kTintTeal, 32, SDVIconAnimSparkle)];
        UIStackView *hpTxt = mkVStack(1.5);
        [hpTxt addArrangedSubview:mkLabel([NSString stringWithFormat:SDVL(@"Active Hot-Patch v%@ (Base IPA v" kSDVAppVersion @")", @"Đang chạy Bản vá nóng v%@ (IPA gốc v" kSDVAppVersion @")"), effVer], 13.5, UIFontWeightSemibold, kInkPrimary)];
        [hpTxt addArrangedSubview:mkLabel([NSString stringWithFormat:@"SHA-256 %@… · %ld %@", shaShort, (long)[activeHp[@"fileCount"] integerValue], SDVL(@"files", @"tệp")], 11.5, UIFontWeightRegular, kInkSecondary)];
        SDVAppleButton *rbBtn = mkIOSButton(SDVL(@"Rollback", @"Về gốc IPA"), @"arrow.uturn.backward", [kTintOrange colorWithAlphaComponent:0.14], kTintOrange, 12, UIEdgeInsetsMake(7, 10, 7, 10));
        [rbBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
        [rbBtn addTarget:self action:@selector(rollbackHotPatchTapped) forControlEvents:UIControlEventTouchUpInside];
        [hpRow addArrangedSubview:hpTxt];
        [hpRow addArrangedSubview:rbBtn];
        [_pane addArrangedSubview:mkGroupedCard(hpRow, UIEdgeInsetsMake(11, 14, 11, 14))];
    }

    [_pane addArrangedSubview:mkSectionTitle(SDVL(@"Community & Support", @"Cộng đồng & Ủng hộ"))];
    [_pane addArrangedSubview:[self makeDiscordHeroCardWithSubtitle:nil]];

    // Quick Support / Donate Card pointing directly to Tab 9 (VietQR + Ko-fi)
    {
        UIStackView *dRow = mkHStack(10);
        [dRow addArrangedSubview:mkAnimatedIconBadge(@"cup.and.saucer.fill", rgb(0xF43F5E), 32, SDVIconAnimWiggle)];
        UIStackView *dTxt = mkVStack(1.5);
        [dTxt addArrangedSubview:mkLabel(SDVL(@"Support Garden Launcher", @"Ủng hộ Garden Launcher"), 14.0, UIFontWeightSemibold, kInkPrimary)];
        [dTxt addArrangedSubview:mkLabel(SDVL(@"VietQR (Vietnam) · Ko-fi (International)", @"VietQR (Ngân hàng VN) · Ko-fi (Quốc tế)"), 12.0, UIFontWeightRegular, kInkSecondary)];
        [dRow addArrangedSubview:dTxt];
        [dRow addArrangedSubview:[UIView new]];
        SDVAppleButton *goDonateBtn = mkIOSButton(SDVL(@"Donate", @"Ủng hộ"), @"heart.fill", rgba(0xF43F5E, 0.15), rgb(0xE11D48), 12.5, UIEdgeInsetsMake(7, 11, 7, 11));
        [goDonateBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
        [goDonateBtn addTarget:self action:@selector(switchToDonateTab) forControlEvents:UIControlEventTouchUpInside];
        [dRow addArrangedSubview:goDonateBtn];
        [_pane addArrangedSubview:mkGroupedCard(dRow, UIEdgeInsetsMake(11, 14, 11, 14))];
    }

    [_pane addArrangedSubview:mkSectionTitle(SDVL(@"Open-Source Credits", @"Đội ngũ & Mã nguồn mở"))];
    _creditCard = mkGroupedRows(@[
        [self mkCreditRow:SDVL(@"ORIGINAL GAME", @"GAME GỐC") name:@"ConcernedApe (Eric Barone)" detail:SDVL(@"Creator of Stardew Valley. All rights belong to ConcernedApe LLC.", @"Tác giả Stardew Valley. Mọi bản quyền thuộc về ConcernedApe LLC.") url:@"https://www.stardewvalley.net" urlLabel:@"Web"],
        [self mkCreditRow:SDVL(@"iOS PORT FOUNDATION (MIT)", @"NỀN TẢNG iOS PORT (MIT)") name:@"DeadAKJ — SDViosport" detail:SDVL(@".NET 8 iOS host, MonoGame & SMAPI runtime foundation.", @"Host .NET 8 iOS, MonoGame và nền tảng tích hợp SMAPI.") url:@"https://github.com/DeadAKJ/SDViosport" urlLabel:@"GitHub"],
        [self mkCreditRow:SDVL(@"MOD LOADER (LGPL-3.0)", @"TRÌNH NẠP MOD (LGPL-3.0)") name:@"SMAPI — Pathoschild" detail:SDVL(@"Stardew Modding API and the NexusMods community.", @"Stardew Modding API và cộng đồng modder toàn cầu.") url:@"https://smapi.io" urlLabel:@"smapi.io"],
        [self mkCreditRow:SDVL(@"CONTRIBUTOR · GAMEPAD & UX", @"ĐÓNG GÓP · TAY CẦM & UX") name:@"Nguyễn Ngọc Nguyên (Mudkip267)" detail:SDVL(@"CoreHaptics dual-motor rumble, UI Info Suite 2 & Seasonal Portrait fixes, cutscene SKIP, shop scroll & SoundBank audio.", @"Rung CoreHaptics 2 mô-tơ, tương thích UI Info Suite 2 & chân dung theo mùa, nút SKIP, cuộn Shop & âm thanh SoundBank.") url:@"https://github.com/Mudkip267/Garden-Launcher-iOS" urlLabel:@"GitHub"],
        [self mkCreditRow:SDVL(@"LAUNCHER & MOD MANAGER (MIT)", @"LAUNCHER & MOD MANAGER (MIT)") name:@"Garden Launcher iOS (v" kSDVAppVersion @")" detail:SDVL(@"Global bilingual 0% JIT launcher for iOS / iPadOS 14–27+.", @"Launcher sạch 0% JIT song ngữ Anh/Việt cho iOS / iPadOS 14–27+.") url:@"https://github.com/hanprm9-dot/Garden-Launcher-iOS" urlLabel:@"GitHub"]
    ], 14);
    [_pane addArrangedSubview:_creditCard];

    [_pane addArrangedSubview:mkSectionTitle(SDVL(@"Support the Developer", @"Ủng hộ tác giả"))];
    UIStackView *supBox = mkVStack(10);
    UIStackView *supHdr = mkHStack(10);
    [supHdr addArrangedSubview:mkAnimatedIconBadge(@"heart.fill", kTintPink, 28, SDVIconAnimPulse)];
    [supHdr addArrangedSubview:mkLabel(SDVL(@"Buy Stardew Valley to support ConcernedApe!", @"Mua game bản quyền để ủng hộ ConcernedApe!"), 14, UIFontWeightSemibold, kInkPrimary)];
    [supBox addArrangedSubview:supHdr];

    UIStackView *storeRow = mkHStack(8);
    storeRow.distribution = UIStackViewDistributionFillEqually;
    SDVAppleButton *appStoreBtn = mkIOSButton(@"App Store (iOS)", @"bag.fill", kTintBlue, UIColor.whiteColor, 13.5, UIEdgeInsetsMake(10, 10, 10, 10));
    appStoreBtn.accessibilityValue = @"https://apps.apple.com/app/id1406710800";
    [appStoreBtn addTarget:self action:@selector(openExternalLink:) forControlEvents:UIControlEventTouchUpInside];
    SDVAppleButton *steamBtn = mkIOSButton(@"Steam (PC)", @"desktopcomputer", kBgCardSubtle, kInkPrimary, 13.5, UIEdgeInsetsMake(10, 10, 10, 10));
    steamBtn.accessibilityValue = @"https://store.steampowered.com/app/413150/Stardew_Valley/";
    [steamBtn addTarget:self action:@selector(openExternalLink:) forControlEvents:UIControlEventTouchUpInside];
    [storeRow addArrangedSubview:appStoreBtn];
    [storeRow addArrangedSubview:steamBtn];
    [supBox addArrangedSubview:storeRow];
    [_pane addArrangedSubview:mkGroupedCard(supBox, UIEdgeInsetsMake(12, 14, 12, 14))];
}

-(void)switchToCreditTab {
    _tab = 7;
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    [self renderAll:YES];
    [_scroll setContentOffset:CGPointZero animated:NO];
}

-(void)onLauncherUpdateNotification:(NSNotification *)n {
    (void)n;
    if (!self.isViewLoaded || !_pane || _veil) return;
    [self updateSidebarChrome];
    if (_tab != 6 && _tab != 8) {
        [self renderAll:NO];
    }
}

-(UIView *)buildLauncherUpdateCard:(NSDictionary *)info {
    NSString *ver = info[@"version"] ?: @"?";
    NSString *dateStr = info[@"date"] ?: @"";
    NSString *summary = info[@"summary"] ?: @"";
    NSString *updateId = info[@"updateId"] ?: @"";
    BOOL canHotPatch = [info[@"canHotPatch"] boolValue];
    long long hpSize = [info[@"hotpatchSize"] respondsToSelector:@selector(longLongValue)] ? [info[@"hotpatchSize"] longLongValue] : 0;
    BOOL isIos16Plus = (NSProcessInfo.processInfo.operatingSystemVersion.majorVersion >= 16);
    NSString *ipaLabel = isIos16Plus
        ? SDVL(@"Download IPA (iOS 16–27+)", @"Tải IPA (iOS 16–27+)")
        : SDVL(@"Download IPA (iOS 14–15)", @"Tải IPA (iOS 14–15)");
    NSString *dlUrl = sdvRecommendedUpdateDownloadURL(info);
    NSString *relUrl = info[@"releaseUrl"] ?: @"https://github.com/hanprm9-dot/Garden-Launcher-iOS/releases/latest";

    UIStackView *box = mkVStack(8);

    UIStackView *hdr = mkHStack(10);
    [hdr addArrangedSubview:mkAnimatedIconBadge(canHotPatch ? @"bolt.horizontal.circle.fill" : @"arrow.down.circle.fill", kTintGreen, 32, SDVIconAnimSparkle)];
    UIStackView *hdrTxt = mkVStack(1.5);
    NSString *titlePrefix = canHotPatch ? SDVL(@"Quick Update Ready", @"Có Bản cập nhật nhanh") : SDVL(@"New Release Available", @"Có phiên bản mới");
    NSString *titleText = dateStr.length
        ? [NSString stringWithFormat:@"%@ — v%@ (%@)", titlePrefix, ver, dateStr]
        : [NSString stringWithFormat:@"%@ — v%@", titlePrefix, ver];
    [hdrTxt addArrangedSubview:mkLabel(titleText, 14, UIFontWeightSemibold, kInkPrimary)];
    if (canHotPatch) {
        NSString *szTxt = (hpSize > 0) ? [NSString stringWithFormat:@"~%.0f KB · ", MAX(1.0, (double)hpSize / 1024.0)] : @"";
        [hdrTxt addArrangedSubview:mkLabel([NSString stringWithFormat:SDVL(@"OTA Hot-Patch (%@SHA-256 verified) — no IPA re-signing required.", @"Cập nhật trực tiếp trong app (%@SHA-256) — không cần ký lại IPA."), szTxt], 11.5, UIFontWeightMedium, kTintGreen)];
    } else {
        [hdrTxt addArrangedSubview:mkLabel(SDVL(@"Install over your current app (same Bundle ID) to keep 100% of Saves & Mods.", @"Cài đè cùng Bundle ID để giữ nguyên 100% File Save & Mod."), 11.5, UIFontWeightRegular, kInkSecondary)];
    }
    [hdr addArrangedSubview:hdrTxt];
    [box addArrangedSubview:hdr];

    if (summary.length) {
        UIStackView *sumBox = mkVStack(4);
        [sumBox addArrangedSubview:mkLabel(SDVL(@"What's New:", @"Có gì mới:"), 12, UIFontWeightSemibold, kTintBlue)];
        UILabel *sumLbl = mkLabel(summary, 12.5, UIFontWeightRegular, kInkPrimary);
        sumLbl.numberOfLines = 0;
        [sumBox addArrangedSubview:sumLbl];
        UIView *sumWrap = mkGroupedCard(sumBox, UIEdgeInsetsMake(9, 11, 9, 11));
        sumWrap.backgroundColor = kBgCardSubtle;
        [box addArrangedSubview:sumWrap];
    }

    UIStackView *btnRow = mkHStack(8);
    if (canHotPatch) {
        SDVAppleButton *hpBtn = mkIOSButton(SDVL(@"Install Hot-Patch", @"Cập nhật nhanh"), @"bolt.fill", kTintGreen, UIColor.whiteColor, 13, UIEdgeInsetsMake(9, 12, 9, 12));
        [hpBtn addTarget:self action:@selector(installHotPatchTapped:) forControlEvents:UIControlEventTouchUpInside];
        [btnRow addArrangedSubview:hpBtn];

        SDVAppleButton *ipaSubBtn = mkIOSButton(SDVL(@"Get IPA", @"Tải IPA"), @"arrow.down.to.line.compact", [kTintBlue colorWithAlphaComponent:0.13], kTintBlue, 12.5, UIEdgeInsetsMake(9, 10, 9, 10));
        ipaSubBtn.accessibilityValue = dlUrl;
        [ipaSubBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
        [ipaSubBtn addTarget:self action:@selector(openExternalLink:) forControlEvents:UIControlEventTouchUpInside];
        [btnRow addArrangedSubview:ipaSubBtn];
    } else {
        SDVAppleButton *dlBtn = mkIOSButton(ipaLabel, @"arrow.down.to.line.compact", kTintGreen, UIColor.whiteColor, 13, UIEdgeInsetsMake(9, 12, 9, 12));
        dlBtn.accessibilityValue = dlUrl;
        [dlBtn addTarget:self action:@selector(openExternalLink:) forControlEvents:UIControlEventTouchUpInside];
        [btnRow addArrangedSubview:dlBtn];
    }

    SDVAppleButton *ghBtn = mkIOSButton(@"GitHub", @"arrow.up.right.square", [kTintBlue colorWithAlphaComponent:0.13], kTintBlue, 12.5, UIEdgeInsetsMake(9, 11, 9, 11));
    ghBtn.accessibilityValue = relUrl;
    [ghBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
    [ghBtn addTarget:self action:@selector(openExternalLink:) forControlEvents:UIControlEventTouchUpInside];

    SDVAppleButton *skipBtn = mkIOSButton(SDVL(@"Later", @"Để sau"), @"xmark", kBgCardSubtle, kInkSecondary, 12.5, UIEdgeInsetsMake(9, 10, 9, 10));
    skipBtn.accessibilityValue = updateId;
    [skipBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
    [skipBtn addTarget:self action:@selector(dismissLauncherUpdateTapped:) forControlEvents:UIControlEventTouchUpInside];

    [btnRow addArrangedSubview:ghBtn];
    if (_tab != 7) [btnRow addArrangedSubview:skipBtn];
    [box addArrangedSubview:btnRow];

    UIView *card = mkGroupedCard(box, UIEdgeInsetsMake(12, 13, 12, 13));
    card.layer.borderWidth = 1.0;
    card.layer.borderColor = [kTintGreen colorWithAlphaComponent:0.45].CGColor;
    return card;
}

-(void)installHotPatchTapped:(UIButton *)sender {
    (void)sender;
    if (_veil) return;
    NSDictionary *info = sdvAvailableLauncherUpdate(YES);
    if (![info[@"canHotPatch"] boolValue]) return;
    NSString *docs = _root.path.length ? _root.path : [fm() URLsForDirectory:NSDocumentDirectory inDomains:NSUserDomainMask].firstObject.path;
    NSString *ver = info[@"version"] ?: @"?";
    __block NSUInteger deployed = 0;
    [self work:SDVL(@"Downloading & verifying Hot-Patch (SHA-256)…", @"Đang tải & xác thực gói cập nhật nhanh (SHA-256)…") action:^{
        deployed = sdvInstallHotPatchSync(info, docs);
        if (self->_root && [gameDataStatus(docs)[@"ready"] boolValue]) {
            [self scan:self->_root];
        }
    } done:^{
        [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeSuccess];
        self->_message = [NSString stringWithFormat:SDVL(@"Updated to v%@ (%lu files)! Close and reopen the app to apply.", @"Đã cập nhật nhanh lên v%@ (%lu tệp)! Đóng và mở lại app để áp dụng."), ver, (unsigned long)deployed];
        self->_messageIsError = NO;
        [self updateSidebarChrome];
        [self renderAll:YES];

        UIAlertController *a = [UIAlertController alertControllerWithTitle:[NSString stringWithFormat:SDVL(@"Updated to v%@!", @"Đã cập nhật lên v%@!"), ver]
            message:[NSString stringWithFormat:SDVL(@"Verified SHA-256 and installed %lu updated files.\n\nSave your progress if in-game, then close and reopen Garden Launcher to apply.", @"Đã xác thực SHA-256 và áp dụng %lu tệp cập nhật.\n\nLưu game nếu đang chơi, sau đó đóng và mở lại Garden Launcher để áp dụng."), (unsigned long)deployed]
            preferredStyle:UIAlertControllerStyleAlert];
        [a addAction:[UIAlertAction actionWithTitle:@"OK" style:UIAlertActionStyleDefault handler:nil]];
        [self presentSafely:a];
    }];
}

-(void)rollbackHotPatchTapped {
    if (_veil) return;
    NSString *docs = _root.path.length ? _root.path : [fm() URLsForDirectory:NSDocumentDirectory inDomains:NSUserDomainMask].firstObject.path;
    UIAlertController *a = [UIAlertController alertControllerWithTitle:SDVL(@"Rollback to Base IPA?", @"Khôi phục về bản gốc IPA?")
        message:[NSString stringWithFormat:SDVL(@"Removes the active Hot-Patch and restores original v%@ IPA files. All Saves & Mods remain intact.", @"Gỡ Bản vá nóng hiện tại và khôi phục tệp gốc IPA v%@. Toàn bộ Save & Mod vẫn giữ nguyên."), kSDVAppVersion]
        preferredStyle:UIAlertControllerStyleAlert];
    [a addAction:[UIAlertAction actionWithTitle:SDVL(@"Cancel", @"Hủy") style:UIAlertActionStyleCancel handler:nil]];
    [a addAction:[UIAlertAction actionWithTitle:SDVL(@"Rollback", @"Khôi phục") style:UIAlertActionStyleDestructive handler:^(UIAlertAction *ac) {
        (void)ac;
        [self work:SDVL(@"Restoring base IPA files…", @"Đang khôi phục tệp gốc từ IPA…") action:^{
            sdvRollbackHotPatchSync(docs);
            if (self->_root && [gameDataStatus(docs)[@"ready"] boolValue]) {
                [self scan:self->_root];
            }
        } done:^{
            [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeSuccess];
            self->_message = [NSString stringWithFormat:SDVL(@"Restored base IPA v%@. Reopen app to apply.", @"Đã khôi phục bản gốc IPA v%@. Mở lại app để áp dụng."), kSDVAppVersion];
            self->_messageIsError = NO;
            [self updateSidebarChrome];
            [self renderAll:YES];
        }];
    }]];
    [self presentSafely:a];
}

-(void)dismissLauncherUpdateTapped:(UIButton *)sender {
    NSString *updId = sender.accessibilityValue;
    if (updId.length) {
        sdvDismissLauncherUpdate(updId);
        [self renderAll:YES];
    }
}

-(void)manualCheckUpdateTapped {
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    _message = SDVL(@"Checking GitHub for updates…", @"Đang kiểm tra bản cập nhật từ GitHub…");
    _messageIsError = NO;
    [self renderAll:NO];
    __weak typeof(self) weakSelf = self;
    sdvCheckLauncherUpdate(YES, ^(NSDictionary *updateInfo, NSString *statusMsg) {
        (void)updateInfo;
        __strong typeof(weakSelf) strongSelf = weakSelf;
        if (!strongSelf) return;
        strongSelf->_message = statusMsg ?: SDVL(@"Update check complete.", @"Đã hoàn tất kiểm tra cập nhật.");
        strongSelf->_messageIsError = NO;
        [strongSelf renderAll:YES];
    });
}

-(void)openBugReportModal {
    if (_veil) return;
    _tab = 6;
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    [self renderAll:YES];
}

-(UIView *)makeDiscordHeroCardWithSubtitle:(NSString *)subtitle {
    SDVDiscordHeroCard *card = [[SDVDiscordHeroCard alloc] initWithCustomSubtitle:subtitle];
    [card addTarget:self action:@selector(openDiscordServerTapped:) forControlEvents:UIControlEventTouchUpInside];
    return card;
}

-(void)openDiscordServerTapped:(UIControl *)sender {
    NSString *s = sdvDiscordInviteURL();
    if (!s.length) return;
    UIPasteboard.generalPasteboard.string = s;
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleMedium] impactOccurred];
    if ([sender isKindOfClass:SDVDiscordHeroCard.class]) {
        [(SDVDiscordHeroCard *)sender playTapCelebration];
    } else if ([sender isKindOfClass:SDVDiscordPillControl.class]) {
        [(SDVDiscordPillControl *)sender playTapCelebration];
    }
    NSURL *u = [NSURL URLWithString:s];
    if (!u) return;
    NSTimeInterval delay = UIAccessibilityIsReduceMotionEnabled() ? 0.0 : 0.20;
    __weak typeof(self) weakSelf = self;
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, (int64_t)(delay * NSEC_PER_SEC)), dispatch_get_main_queue(), ^{
        [UIApplication.sharedApplication openURL:u options:@{} completionHandler:^(BOOL ok) {
            if (!ok) {
                __strong typeof(weakSelf) strongSelf = weakSelf;
                if (!strongSelf) return;
                strongSelf->_message = [NSString stringWithFormat:SDVL(@"Copied Discord invite link to clipboard: %@", @"Đã sao chép link mời Discord vào bộ nhớ tạm: %@"), s];
                strongSelf->_messageIsError = NO;
                [strongSelf renderAll:NO];
            }
        }];
    });
}

-(void)openExternalLink:(UIButton *)btn {
    NSString *s = btn.accessibilityValue;
    if (!s.length) return;
    NSURL *u = [NSURL URLWithString:s];
    if (u) {
        [UIApplication.sharedApplication openURL:u options:@{} completionHandler:nil];
    }
    UIPasteboard.generalPasteboard.string = s;
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    _message = [NSString stringWithFormat:SDVL(@"Opened & copied link: %@", @"Đã mở và sao chép liên kết: %@"), s];
    _messageIsError = NO;
    [self renderAll:NO];
}

#ifdef GARDEN_IN_GAME
-(void)enterLiveMenuBarMode {
    if (_veil) return;
    [_uiCfg saveToDocuments:_root.path];
    void (^cb)(void) = self.onRequestLiveMenuBarMode;
    void (^closeCb)(void) = self.onRequestClose;
    if (closeCb) {
        closeCb();
        if (cb) dispatch_after(dispatch_time(DISPATCH_TIME_NOW, (int64_t)(0.18 * NSEC_PER_SEC)), dispatch_get_main_queue(), cb);
        return;
    }
    if (cb) cb();
}
#endif

// ---- Mod Library Actions ----
-(void)modSearchEditingEnded:(UITextField *)tf {
    _modSearchQuery = tf.text ?: @"";
    [self renderAll:NO];
}

-(void)modFilterSegChanged:(UISegmentedControl *)seg {
    _modFilterMode = seg.selectedSegmentIndex;
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    [self renderAll:NO];
}

-(void)openModConfigEditorTapped:(UIButton *)btn {
    NSInteger idx = btn.tag - 9000;
    if (idx < 0 || idx >= (NSInteger)_catalog.count) return;
    NSDictionary *m = _catalog[(NSUInteger)idx];
    NSString *cfgPath = m[@"configPath"];
    if (![cfgPath isKindOfClass:NSString.class] || !cfgPath.length || ![fm() fileExistsAtPath:cfgPath]) {
        [self alert:SDVL(@"No config.json Yet", @"Chưa có config.json") text:SDVL(@"Launch the game once with this mod enabled to generate config.json.", @"Chạy game 1 lần để mod tạo tệp config.json rồi mở lại.")];
        return;
    }
    SDVModConfigEditorController *ed = [SDVModConfigEditorController new];
    NSString *savedModName = [(m[@"name"] ?: m[@"cleanFolder"] ?: @"Mod") copy];
    ed.modName = savedModName;
    ed.configPath = cfgPath;
    __weak typeof(self) weakSelf = self;
    ed.onSaved = ^{
        __strong typeof(weakSelf) s = weakSelf;
        if (!s) return;
        s->_message = [NSString stringWithFormat:SDVL(@"Saved config.json for %@.", @"Đã lưu config.json của %@."), savedModName];
        s->_messageIsError = NO;
        [s renderAll:NO];
    };
    UINavigationController *nav = [[UINavigationController alloc] initWithRootViewController:ed];
    nav.navigationBarHidden = YES;
    nav.modalPresentationStyle = UIModalPresentationFormSheet;
    [self presentSafely:nav];
}

-(void)healCaseSensitivityTapped {
    if (_veil) return;
    __block NSDictionary *res = nil;
    [self work:SDVL(@"Repairing APFS case mismatches…", @"Đang quét & sửa lệch chữ Hoa/Thường APFS…") action:^{
        [self access:YES block:^(NSURL *r) {
            res = sdvHealInstalledCaseSensitivity(r.path);
            syncContentPackLocaleFallbacks(r.path);
            [self scan:r];
        }];
    } done:^{
        NSUInteger fj = [res[@"fixedJson"] unsignedIntegerValue];
        NSUInteger fd = [res[@"fixedDll"] unsignedIntegerValue];
        NSUInteger fc = [res[@"fixedContent"] unsignedIntegerValue];
        NSUInteger tot = fj + fd + fc;
        self->_message = (tot > 0)
            ? [NSString stringWithFormat:SDVL(@"Fixed %lu APFS case issues (%lu JSON/i18n, %lu EntryDll, %lu Content).", @"Đã sửa %lu tệp lệch chữ Hoa/Thường (%lu JSON/i18n, %lu EntryDll, %lu Content)."), (unsigned long)tot, (unsigned long)fj, (unsigned long)fd, (unsigned long)fc]
            : SDVL(@"Mods/ and Content/ already match APFS case 100%.", @"Toàn bộ Mods/ và Content/ đã chuẩn chữ Hoa/Thường APFS 100%.");
        self->_messageIsError = NO;
        [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeSuccess];
        [self renderAll:NO];
    }];
}

-(void)openModProfilesSheet:(UIButton *)sender {
    (void)sender;
    if (_veil || !_root.path.length) return;
    NSArray<NSDictionary *> *profiles = sdvListSavedModProfiles(_root.path);
    UIAlertController *sh = [UIAlertController alertControllerWithTitle:SDVL(@"Mod Profiles & Safe Mode", @"Hồ sơ Mod & Chế độ An toàn")
        message:SDVL(@"Switch modpacks or disable external mods temporarily without deleting files.", @"Chuyển nhanh bộ Mod hoặc bật Safe Mode tắt tạm Mod ngoài không mất tệp.")
        preferredStyle:UIAlertControllerStyleActionSheet];

    __weak typeof(self) weakSelf = self;
    void (^applyMode)(NSString *, NSString *) = ^(NSString *mode, NSString *doneText) {
        __strong typeof(weakSelf) s = weakSelf;
        if (!s) return;
        __block NSUInteger changed = 0;
        [s work:SDVL(@"Switching mod profile…", @"Đang chuyển Hồ sơ Mod…") action:^{
            [s access:YES block:^(NSURL *r) {
                changed = sdvApplyModProfileMode(r.path, mode);
                [s scan:r];
            }];
        } done:^{
            s->_message = [NSString stringWithFormat:SDVL(@"%@ (%lu mods updated). Reopen app to apply.", @"%@ (đổi %lu mod). Mở lại app để áp dụng."), doneText, (unsigned long)changed];
            s->_messageIsError = NO;
            [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeSuccess];
            [s renderAll:NO];
        }];
    };

    [sh addAction:[UIAlertAction actionWithTitle:SDVL(@"Save Current Mods as Profile…", @"Lưu bộ Mod hiện tại thành Hồ sơ…") style:UIAlertActionStyleDefault handler:^(UIAlertAction *a) {
        (void)a;
        __strong typeof(weakSelf) s = weakSelf;
        if (!s) return;
        UIAlertController *inp = [UIAlertController alertControllerWithTitle:SDVL(@"New Mod Profile", @"Lưu Hồ sơ Mod mới")
            message:SDVL(@"Name this mod setup (e.g. SVE, Co-op, Vanilla):", @"Đặt tên bộ Mod hiện tại (VD: SVE, Co-op, Gọn nhẹ):")
            preferredStyle:UIAlertControllerStyleAlert];
        [inp addTextFieldWithConfigurationHandler:^(UITextField *tf) {
            tf.placeholder = SDVL(@"Profile name", @"Tên hồ sơ");
            tf.autocapitalizationType = UITextAutocapitalizationTypeWords;
        }];
        [inp addAction:[UIAlertAction actionWithTitle:SDVL(@"Cancel", @"Hủy") style:UIAlertActionStyleCancel handler:nil]];
        [inp addAction:[UIAlertAction actionWithTitle:SDVL(@"Save", @"Lưu") style:UIAlertActionStyleDefault handler:^(UIAlertAction *ac) {
            (void)ac;
            NSString *pName = [inp.textFields.firstObject.text stringByTrimmingCharactersInSet:NSCharacterSet.whitespaceAndNewlineCharacterSet];
            if (!pName.length) return;
            [s work:SDVL(@"Saving profile…", @"Đang lưu Hồ sơ…") action:^{
                [s access:YES block:^(NSURL *r) {
                    sdvSaveModProfileNamed(r.path, pName);
                }];
            } done:^{
                s->_message = [NSString stringWithFormat:SDVL(@"Saved profile \"%@\".", @"Đã lưu hồ sơ \"%@\"."), pName];
                s->_messageIsError = NO;
                [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeSuccess];
                [s renderAll:NO];
            }];
        }]];
        [s presentSafely:inp];
    }]];

    for (NSDictionary *pr in profiles) {
        NSString *pName = pr[@"name"] ?: @"Profile";
        NSInteger cnt = [pr[@"count"] integerValue];
        NSString *title = [NSString stringWithFormat:SDVL(@"Load \"%@\" (%ld mods)", @"Nạp \"%@\" (%ld mod)"), pName, (long)cnt];
        [sh addAction:[UIAlertAction actionWithTitle:title style:UIAlertActionStyleDefault handler:^(UIAlertAction *a) {
            (void)a;
            applyMode([@"profile:" stringByAppendingString:pName], [NSString stringWithFormat:SDVL(@"Loaded profile \"%@\"", @"Đã nạp hồ sơ \"%@\""), pName]);
        }]];
    }

    [sh addAction:[UIAlertAction actionWithTitle:SDVL(@"Enable All Installed Mods", @"Bật tất cả Mod") style:UIAlertActionStyleDefault handler:^(UIAlertAction *a) {
        (void)a;
        applyMode(@"all_on", SDVL(@"Enabled all mods", @"Đã bật tất cả Mod"));
    }]];

    [sh addAction:[UIAlertAction actionWithTitle:SDVL(@"Safe Mode (Disable External Mods)", @"Safe Mode (Tắt tạm Mod ngoài)") style:UIAlertActionStyleDestructive handler:^(UIAlertAction *a) {
        (void)a;
        applyMode(@"safe_mode", SDVL(@"Safe Mode enabled", @"Đã bật Safe Mode"));
    }]];

    if (profiles.count > 0) {
        [sh addAction:[UIAlertAction actionWithTitle:SDVL(@"Delete Saved Profile…", @"Xóa Hồ sơ đã lưu…") style:UIAlertActionStyleDestructive handler:^(UIAlertAction *a) {
            (void)a;
            __strong typeof(weakSelf) s = weakSelf;
            if (!s) return;
            UIAlertController *delSh = [UIAlertController alertControllerWithTitle:SDVL(@"Delete Profile", @"Chọn Hồ sơ cần xóa") message:nil preferredStyle:UIAlertControllerStyleActionSheet];
            for (NSDictionary *pr in profiles) {
                NSString *pName = pr[@"name"] ?: @"";
                if (!pName.length) continue;
                [delSh addAction:[UIAlertAction actionWithTitle:[NSString stringWithFormat:SDVL(@"Delete \"%@\"", @"Xóa \"%@\""), pName] style:UIAlertActionStyleDestructive handler:^(UIAlertAction *da) {
                    (void)da;
                    sdvDeleteModProfileNamed(s->_root.path, pName);
                    s->_message = [NSString stringWithFormat:SDVL(@"Deleted profile \"%@\".", @"Đã xóa hồ sơ \"%@\"."), pName];
                    s->_messageIsError = NO;
                    [s renderAll:NO];
                }]];
            }
            [delSh addAction:[UIAlertAction actionWithTitle:SDVL(@"Cancel", @"Hủy") style:UIAlertActionStyleCancel handler:nil]];
            [s presentSafely:delSh];
        }]];
    }

    [sh addAction:[UIAlertAction actionWithTitle:SDVL(@"Close", @"Đóng") style:UIAlertActionStyleCancel handler:nil]];
    [self presentSafely:sh];
}

-(void)toggleModSwitch:(UISwitch *)sw {
    NSInteger idx = sw.tag;
    if (idx < 0 || idx >= (NSInteger)_catalog.count) return;
    NSDictionary *m = _catalog[idx];
    NSString *topFolder = m[@"topFolder"];
    NSString *modName = m[@"name"];
    BOOL targetOn = sw.isOn;
    [self work:targetOn ? SDVL(@"Enabling mod…", @"Đang bật mod…") : SDVL(@"Disabling mod…", @"Đang tắt mod…") action:^{
        [self access:YES block:^(NSURL *r) {
            toggleModEnabled(r.path, topFolder);
            [self scan:r];
        }];
    } done:^{
        self->_plan = nil;
        self->_message = [NSString stringWithFormat:targetOn ? SDVL(@"Enabled %@. Reopen app to apply.", @"Đã bật %@. Mở lại app để áp dụng.") : SDVL(@"Disabled %@. Reopen app to apply.", @"Đã tắt %@. Mở lại app để áp dụng."), modName];
        self->_messageIsError = NO;
        [self renderAll:NO];
    }];
}

-(void)askDeleteMod:(UIButton *)btn {
    NSInteger idx = btn.tag;
    if (idx < 0 || idx >= (NSInteger)_catalog.count) return;
    NSDictionary *m = _catalog[idx];
    NSString *topFolder = m[@"topFolder"];
    NSString *modName = m[@"name"];
    UIAlertController *a = [UIAlertController alertControllerWithTitle:SDVL(@"Delete Mod?", @"Xóa mod này?") message:[NSString stringWithFormat:SDVL(@"Remove %@ from Mods?", @"Xóa sạch %@ khỏi Mods?"), modName] preferredStyle:UIAlertControllerStyleAlert];
    [a addAction:[UIAlertAction actionWithTitle:SDVL(@"Keep", @"Giữ lại") style:UIAlertActionStyleCancel handler:nil]];
    [a addAction:[UIAlertAction actionWithTitle:SDVL(@"Delete", @"Xóa") style:UIAlertActionStyleDestructive handler:^(UIAlertAction *ac) {
        (void)ac;
        [self work:SDVL(@"Deleting mod…", @"Đang xóa mod…") action:^{
            [self access:YES block:^(NSURL *r) {
                deleteModFolder(r.path, topFolder);
                [self scan:r];
            }];
        } done:^{
            self->_plan = nil;
            [self->_stagedFiles removeAllObjects];
            self->_message = [NSString stringWithFormat:SDVL(@"Deleted %@.", @"Đã xóa sạch %@."), modName];
            self->_messageIsError = NO;
            [self renderAll:NO];
        }];
    }]];
    [self presentSafely:a];
}

// ---- Core Work / Storage / Multi-File Picker / Batch Install Engine ----
-(void)alert:(NSString *)title text:(NSString *)s {
    UIAlertController *a = [UIAlertController alertControllerWithTitle:title message:s preferredStyle:UIAlertControllerStyleAlert];
    [a addAction:[UIAlertAction actionWithTitle:SDVL(@"Close", @"Đóng") style:UIAlertActionStyleCancel handler:nil]];
    [self presentSafely:a];
}

-(void)work:(NSString *)title action:(void(^)(void))fn done:(void(^)(void))done {
    if (_veil) return;
    _veil = [UIView new];
    _veil.backgroundColor = [UIColor colorWithWhite:0.0 alpha:0.35];
    [self.view addSubview:_veil];
    pinAll(_veil, self.view, 0);

    UIVisualEffectView *hud = mkGlassCard(UIBlurEffectStyleSystemThickMaterial, 18);
    hud.translatesAutoresizingMaskIntoConstraints = NO;
    UIStackView *s = mkVStack(12);
    s.alignment = UIStackViewAlignmentCenter;
    UIActivityIndicatorView *spin = [[UIActivityIndicatorView alloc] initWithActivityIndicatorStyle:UIActivityIndicatorViewStyleLarge];
    [spin startAnimating];
    [s addArrangedSubview:spin];
    [s addArrangedSubview:mkLabel(title, 14, UIFontWeightSemibold, kInkPrimary)];
    [hud.contentView addSubview:s];
    pinInsets(s, hud.contentView, UIEdgeInsetsMake(20, 26, 20, 26));
    [_veil addSubview:hud];
    [NSLayoutConstraint activateConstraints:@[
        [hud.centerXAnchor constraintEqualToAnchor:_veil.centerXAnchor],
        [hud.centerYAnchor constraintEqualToAnchor:_veil.centerYAnchor]
    ]];

    dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED, 0), ^{
        @autoreleasepool {
            NSString *error = nil;
            @try { fn(); }
            @catch (NSException *e) { error = e.reason ?: SDVL(@"Operation could not be completed.", @"Không hoàn thành được thao tác."); }
            dispatch_async(dispatch_get_main_queue(), ^{
                [self->_veil removeFromSuperview];
                self->_veil = nil;
                [self renderAll:NO];
                if (error) [self alert:@"Mod Garden" text:error];
                else if (done) done();
            });
        }
    });
}

-(void)access:(BOOL)write block:(void(^)(NSURL *))fn {
#ifdef GARDEN_IN_GAME
    NSURL *local = [fm() URLsForDirectory:NSDocumentDirectory inDomains:NSUserDomainMask].firstObject;
    if (![gameDataStatus(local.path)[@"hasContent"] boolValue] || !dir(join(local.path, @"Mods"))) {
        fail(SDVL(@"Game data is still initializing. Wait until the title screen and try again.", @"Game đang giải nén dữ liệu. Đợi đến màn hình chính rồi thử lại."));
    }
    fn(local);
    return;
#endif
    NSURL *u = _root;
    if (!u) fail(SDVL(@"Select your game folder again.", @"Chọn lại thư mục game."));
    BOOL scoped = [u startAccessingSecurityScopedResource];
    @try {
        NSFileCoordinator *c = [[NSFileCoordinator alloc] initWithFilePresenter:nil];
        NSError *e = nil;
        __block NSException *problem = nil;
        void (^accessor)(NSURL *) = ^(NSURL *r) {
            @try {
                NSDictionary *gst = gameDataStatus(r.path);
                if (!childScope(r.path) && (![gst[@"ready"] boolValue] || !dir(inside(r.path, @"Mods")))) {
                    fail(SDVL(@"Select a folder containing Mods, Content/, and all 4 core PC DLLs (Stardew Valley.dll, StardewValley.GameData.dll, xTile.dll, BmFont.dll).", @"Hãy chọn thư mục chứa Mods, Content/ và đủ 4 tệp .dll lõi PC (Stardew Valley.dll, StardewValley.GameData.dll, xTile.dll, BmFont.dll)."));
                }
                NSError *readError = nil;
                if (![fm() contentsOfDirectoryAtPath:r.path error:&readError]) fail(readError.localizedDescription ?: SDVL(@"iOS denied read access to this folder.", @"iOS chưa cấp quyền đọc thư mục."));
                fn(r);
            } @catch (NSException *ex) { problem = ex; }
        };
        if (write) [c coordinateWritingItemAtURL:u options:NSFileCoordinatorWritingForMerging error:&e byAccessor:accessor];
        else [c coordinateReadingItemAtURL:u options:0 error:&e byAccessor:accessor];
        if (problem) @throw problem;
        if (e) fail(e.localizedDescription);
    } @finally {
        if (scoped) [u stopAccessingSecurityScopedResource];
    }
}

-(void)scan:(NSURL *)r {
    NSDictionary *lib = installed(r.path);
    NSArray<NSDictionary *> *cat = modCatalog(r.path);
    NSArray<NSDictionary *> *issues = sdvDiagnoseMods(r.path);
    NSArray<NSDictionary *> *saves = sdvListSaves(r.path);
    NSArray<NSDictionary *> *qslots = sdvListQuickSavesAndSlots(r.path);
    NSString *h = latest(r);
    NSString *lastName = h ? journal(h)[@"name"] : nil;
    @synchronized(self) {
        _library = lib;
        _catalog = cat;
        _modIssues = issues;
        _savesList = saves;
        _quickSlotsList = qslots;
        _last = lastName;
    }
}

-(void)cleanOrphanModFolderTapped:(UIButton *)btn {
    if (btn.tag < 0 || (NSUInteger)btn.tag >= _modIssues.count) return;
    NSString *folder = _modIssues[(NSUInteger)btn.tag][@"orphanFolder"];
    if (!folder.length) return;
    UIAlertController *a = [UIAlertController alertControllerWithTitle:[NSString stringWithFormat:SDVL(@"Clean broken folder %@?", @"Dọn thư mục lỗi %@?"), folder]
        message:[NSString stringWithFormat:SDVL(@"Deletes Mods/%@ (missing manifest.json). Any disabled .%@ copy is preserved.", @"Xóa thư mục Mods/%@ (thiếu manifest.json). Bản tắt tạm .%@ nếu có được giữ nguyên."), folder, folder]
        preferredStyle:UIAlertControllerStyleAlert];
    [a addAction:[UIAlertAction actionWithTitle:SDVL(@"Cancel", @"Hủy") style:UIAlertActionStyleCancel handler:nil]];
    [a addAction:[UIAlertAction actionWithTitle:SDVL(@"Clean", @"Xóa thư mục lỗi") style:UIAlertActionStyleDestructive handler:^(UIAlertAction *ac) {
        (void)ac;
        [self work:SDVL(@"Cleaning broken folder…", @"Đang dọn thư mục lỗi…") action:^{
            [self access:YES block:^(NSURL *r) {
                NSString *target = inside(gamePath(r.path, @"Mods"), folder);
                if ([fm() fileExistsAtPath:target]) removeItem(target);
                [self scan:r];
            }];
        } done:^{
            self->_message = [NSString stringWithFormat:SDVL(@"Removed broken folder Mods/%@.", @"Đã dọn thư mục lỗi Mods/%@."), folder];
            self->_messageIsError = NO;
            [self renderAll:YES];
        }];
    }]];
    [self presentSafely:a];
}

-(void)refresh {
    [self work:SDVL(@"Scanning game & mods…", @"Đang đọc dữ liệu game…") action:^{
        [self access:NO block:^(NSURL *r) {
            [self scan:r];
#ifndef GARDEN_IN_GAME
            NSData *b = [self->_root bookmarkDataWithOptions:NSURLBookmarkCreationMinimalBookmark includingResourceValuesForKeys:nil relativeToURL:nil error:nil];
            if (b) [NSUserDefaults.standardUserDefaults setObject:b forKey:@"gameFolder"];
#endif
        }];
    } done:nil];
}

static NSArray<UTType *> *sdvAllArchivePickerTypes(void) {
    NSMutableArray<UTType *> *arr = [NSMutableArray arrayWithObjects:UTTypeArchive, UTTypeZIP, UTTypeData, UTTypeItem, UTTypeContent, UTTypePackage, nil];
    for (NSString *ext in @[@"rar", @"7z", @"tar", @"gz", @"tgz", @"bz2", @"tbz2", @"xz", @"txz", @"xnb"]) {
        UTType *t = [UTType typeWithFilenameExtension:ext];
        if (t && ![arr containsObject:t]) [arr addObject:t];
    }
    return arr;
}

-(void)folder { _choosingFolder = YES; _importingGameData = NO; _importingSave = NO; _appendPick = NO; [self picker:@[UTTypeFolder] copy:NO multi:NO]; }
-(void)package { _choosingFolder = NO; _importingGameData = NO; _importingSave = NO; _appendPick = NO; [self picker:sdvAllArchivePickerTypes() copy:YES multi:YES]; }
-(void)pickModFolder { _choosingFolder = NO; _importingGameData = NO; _importingSave = NO; _appendPick = NO; [self picker:@[UTTypeFolder] copy:NO multi:NO]; }
-(void)addMorePackages { _choosingFolder = NO; _importingGameData = NO; _importingSave = NO; _appendPick = YES; [self picker:sdvAllArchivePickerTypes() copy:YES multi:YES]; }
-(void)importGameDataTapped { _choosingFolder = NO; _importingGameData = YES; _importingSave = NO; _appendPick = NO; [self picker:sdvAllArchivePickerTypes() copy:YES multi:NO]; }
-(void)importGameDataFolderTapped { _choosingFolder = NO; _importingGameData = YES; _importingSave = NO; _appendPick = NO; [self picker:@[UTTypeFolder] copy:NO multi:NO]; }

-(void)recheckGameData {
    sdvMigrateDocumentsToHiddenLayout(_root.path);
    syncBundledLidgren(_root.path);
    syncBundledSmapi(_root.path);
    syncBundledMobileControls(_root.path);
    syncContentPackLocaleFallbacks(_root.path);
    NSDictionary *st = gameDataStatus(_root.path);
    if ([st[@"ready"] boolValue]) {
        [self refresh];
        _message = SDVL(@"All required PC 1.6.15 files found! Close and reopen Garden Launcher to play.", @"Đã tìm thấy đầy đủ dữ liệu PC 1.6.15! Đóng và mở lại app để vào Stardew Valley.");
        _messageIsError = NO;
        [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeSuccess];
    } else {
        NSMutableArray *miss = [NSMutableArray array];
        if (![st[@"hasSdvDll"] boolValue]) [miss addObject:@"Stardew Valley.dll"];
        NSArray<NSString *> *missComp = st[@"missingCompanionDlls"];
        if (missComp.count) [miss addObjectsFromArray:missComp];
        if (![st[@"hasContent"] boolValue]) [miss addObject:@"Content/"];
        _message = [NSString stringWithFormat:SDVL(@"Still missing: %@. Import a complete archive or copy into Files → %@ → StardewValley.", @"Vẫn còn thiếu: %@. Nhập gói .ZIP đầy đủ hoặc chép vào Tệp → %@ → StardewValley."), [miss componentsJoinedByString:@", "], sdvAppDisplayName()];
        _messageIsError = YES;
        [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleMedium] impactOccurred];
        [self renderAll:NO];
    }
}

-(void)picker:(NSArray *)types copy:(BOOL)copy multi:(BOOL)multi {
    UIDocumentPickerViewController *p = [[UIDocumentPickerViewController alloc] initForOpeningContentTypes:types asCopy:copy];
    p.allowsMultipleSelection = multi;
    p.modalPresentationStyle = UIModalPresentationFormSheet;
    p.delegate = self;
    [self presentSafely:p];
}

-(void)documentPicker:(UIDocumentPickerViewController *)picker didPickDocumentsAtURLs:(NSArray<NSURL *> *)urls {
    if (!urls.count) return;
    NSArray<NSURL *> *picked = [urls copy];
    if (picker.presentingViewController && !picker.isBeingDismissed) {
        [picker dismissViewControllerAnimated:YES completion:^{ [self handlePickedURLs:picked]; }];
    } else if (picker.isBeingDismissed && picker.transitionCoordinator && [picker.transitionCoordinator animateAlongsideTransition:nil completion:^(id<UIViewControllerTransitionCoordinatorContext> ctx) { (void)ctx; [self handlePickedURLs:picked]; }]) {
        return;
    } else {
        [self handlePickedURLs:picked];
    }
}

-(void)handlePickedURLs:(NSArray<NSURL *> *)urls {
    _message = nil;
    if (_choosingFolder) {
        _root = urls.firstObject; _library = nil; _last = nil; [self refresh]; return;
    }
    if (_importingSave) {
        _importingSave = NO;
        _tab = 2;
        __block NSDictionary *res = nil;
        [self work:SDVL(@"Importing & normalizing save…", @"Đang giải nén & chuẩn hóa File Save…") action:^{
            @try {
                res = sdvImportSavesFromURLs(urls, self->_root.path);
            } @finally {
                for (NSURL *u in urls) {
                    if ([u.path containsString:@"/tmp/"] || [u.path containsString:@"/Inbox/"]) {
                        [fm() removeItemAtURL:u error:nil];
                    }
                }
            }
            self->_savesList = sdvListSaves(self->_root.path);
        } done:^{
            self->_message = res[@"message"] ?: SDVL(@"Save imported successfully!", @"Đã nhập File Save thành công!");
            self->_messageIsError = NO;
            [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeSuccess];
            [self renderAll:YES];
        }];
        return;
    }
    if (_importingGameData) {
        _importingGameData = NO;
        NSURL *zipUrl = urls.firstObject;
        __block NSUInteger extracted = 0;
        [self work:SDVL(@"Extracting game data & Content… (15–40s)", @"Đang giải nén dữ liệu game / Content… (15–40 giây)") action:^{
            BOOL scoped = [zipUrl startAccessingSecurityScopedResource];
            @try {
                extracted = importGameDataZip(zipUrl, self->_root.path);
            } @finally {
                if (scoped) [zipUrl stopAccessingSecurityScopedResource];
                if ([zipUrl.path containsString:@"/tmp/"] || [zipUrl.path containsString:@"/Inbox/"]) {
                    [fm() removeItemAtURL:zipUrl error:nil];
                }
            }
            if ([gameDataStatus(self->_root.path)[@"ready"] boolValue]) {
                [self scan:self->_root];
            }
        } done:^{
            NSDictionary *st = gameDataStatus(self->_root.path);
            BOOL ready = [st[@"ready"] boolValue];
            if (ready) {
                self->_message = [NSString stringWithFormat:SDVL(@"Imported %lu game files! Close and reopen the app to play.", @"Đã nạp thành công %lu tệp dữ liệu game! Đóng và mở lại app để vào game."), (unsigned long)extracted];
                self->_messageIsError = NO;
            } else {
                NSMutableArray *miss = [NSMutableArray array];
                if (![st[@"hasSdvDll"] boolValue]) [miss addObject:@"Stardew Valley.dll"];
                NSArray<NSString *> *mc = st[@"missingCompanionDlls"];
                if (mc.count) [miss addObjectsFromArray:mc];
                if (![st[@"hasContent"] boolValue]) [miss addObject:@"Content/"];
                self->_message = [NSString stringWithFormat:SDVL(@"Extracted %lu files, still missing: %@.", @"Đã giải nén %lu tệp, vẫn còn thiếu: %@."), (unsigned long)extracted, [miss componentsJoinedByString:@", "]];
                self->_messageIsError = YES;
            }
            [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:ready ? UINotificationFeedbackTypeSuccess : UINotificationFeedbackTypeWarning];
            [self renderAll:YES];
        }];
        return;
    }
    _tab = 0;
    BOOL append = _appendPick;
    if (!append) {
        _plan = nil;
        [_stagedFiles removeAllObjects];
        _nextPkgIdx = 0;
        _prefs = @[];
        _translations = [NSMutableDictionary dictionary];
    }
    NSString *msg = (urls.count > 1)
        ? [NSString stringWithFormat:SDVL(@"Extracting %lu mod packages…", @"Đang giải nén %lu gói mod…"), (unsigned long)urls.count]
        : SDVL(@"Extracting & inspecting package…", @"Đang giải nén & kiểm tra gói…");
    [self work:msg action:^{
        if (!append) removeItem(self->_stage);
        mkdirs(self->_stage);
        for (NSURL *u in urls) {
            NSString *sub = join(self->_stage, [NSString stringWithFormat:@"pkg_%03ld", (long)self->_nextPkgIdx++]);
            BOOL scoped = [u startAccessingSecurityScopedResource];
            @try {
                unpack(u, sub);
            } @finally {
                if (scoped) [u stopAccessingSecurityScopedResource];
                NSString *up = u.path ?: @"";
                if ([up containsString:@"/tmp/"] || [up containsString:@"/Inbox/"] || [up containsString:@"-Inbox/"]) {
                    sdvRemoveItemQuiet(up);
                }
            }
            [self->_stagedFiles addObject:u.lastPathComponent ?: @"mod.zip"];
        }
    } done:^{
        [self prepare];
    }];
}

-(void)prepare {
    __block NSDictionary *p = nil;
    [self work:SDVL(@"Analyzing mod contents…", @"Đang đối chiếu với game…") action:^{
        [self access:NO block:^(NSURL *r) {
            p = plan(r.path, self->_stage, self->_prefs, self->_translations, self->_stagedFiles);
        }];
    } done:^{
        if (p[@"translationOwner"] != NSNull.null) {
            NSString *owner = p[@"translationOwner"];
            NSDictionary *combined = p[@"combinedLibrary"] ?: self->_library;
            UIAlertController *a = [UIAlertController alertControllerWithTitle:SDVL(@"Select Target Mod for Translation", @"Chọn mod nhận bản dịch") message:owner.length ? owner : SDVL(@"This package contains i18n files only. Choose the base mod to merge into.", @"Gói chỉ chứa i18n. Chọn đúng mod gốc cho bản dịch này.") preferredStyle:UIAlertControllerStyleAlert];
            for (NSString *key in [combined.allKeys sortedArrayUsingSelector:@selector(compare:)]) {
                NSDictionary *m = combined[key][@"manifest"];
                [a addAction:[UIAlertAction actionWithTitle:field(m, @"Name").length ? field(m, @"Name") : key style:UIAlertActionStyleDefault handler:^(UIAlertAction *ac) {
                    (void)ac;
                    self->_translations[owner] = key;
                    [self prepare];
                }]];
            }
            [a addAction:[UIAlertAction actionWithTitle:SDVL(@"Cancel", @"Hủy") style:UIAlertActionStyleCancel handler:nil]];
            [self presentSafely:a];
        } else if ([p[@"choices"] count]) {
            UIAlertController *a = [UIAlertController alertControllerWithTitle:SDVL(@"Choose XNB Destination", @"Chọn thư mục XNB") message:SDVL(@"Multiple targets match. Pick Portraits for dialogue art or Characters for sprites.", @"Có nhiều thư mục trùng tên. Chọn Portraits cho chân dung hoặc Characters cho nhân vật.") preferredStyle:UIAlertControllerStyleAlert];
            for (NSString *c in p[@"choices"]) {
                [a addAction:[UIAlertAction actionWithTitle:c style:UIAlertActionStyleDefault handler:^(UIAlertAction *ac) {
                    (void)ac;
                    self->_prefs = [@[c] arrayByAddingObjectsFromArray:self->_prefs];
                    [self prepare];
                }]];
            }
            [a addAction:[UIAlertAction actionWithTitle:SDVL(@"Cancel", @"Hủy") style:UIAlertActionStyleCancel handler:nil]];
            [self presentSafely:a];
        } else {
            self->_plan = p;
            [self renderAll:YES];
        }
    }];
}

-(void)paths {
    UIViewController *vc = [UIViewController new];
    vc.title = SDVL(@"Files to Install", @"Tệp sẽ cài");
    UITextView *text = [UITextView new];
    text.editable = NO;
    text.backgroundColor = kBgCanvas;
    text.textColor = kInkPrimary;
    text.font = [UIFont monospacedSystemFontOfSize:12 weight:UIFontWeightRegular];
    text.textContainerInset = UIEdgeInsetsMake(12, 14, 12, 14);
    text.text = [[[_plan[@"map"] allKeys] sortedArrayUsingSelector:@selector(compare:)] componentsJoinedByString:@"\n"];
    vc.view = text;
    UINavigationController *nav = [[UINavigationController alloc] initWithRootViewController:vc];
    nav.modalPresentationStyle = UIModalPresentationFormSheet;
    vc.navigationItem.rightBarButtonItem = [[UIBarButtonItem alloc] initWithTitle:SDVL(@"Close", @"Đóng") style:UIBarButtonItemStyleDone target:self action:@selector(closeSheet)];
    [self presentSafely:nav];
}

-(void)closeSheet { [self dismissViewControllerAnimated:YES completion:nil]; }

#ifdef GARDEN_IN_GAME
-(void)closeManager {
    if (_veil) return;
    [_uiCfg saveToDocuments:_root.path];
    if (self.onRequestClose) { self.onRequestClose(); return; }
    UIViewController *presenter = self.presentingViewController ?: self.navigationController.presentingViewController;
    if (presenter) [presenter dismissViewControllerAnimated:YES completion:nil];
    else [self dismissViewControllerAnimated:YES completion:nil];
}
#endif

-(void)cancelPlan {
    _plan = nil;
    [_stagedFiles removeAllObjects];
    _nextPkgIdx = 0;
    sdvRemoveItemQuiet(_stage);
    [self renderAll:NO];
}

-(void)apply {
    NSArray<NSString *> *mobileWarns = _plan[@"mobileWarnings"];
    if (mobileWarns.count) {
        NSString *detail = [mobileWarns componentsJoinedByString:@"\n• "];
        NSString *msg = [NSString stringWithFormat:SDVL(@"This mod appears to target Android/Mobile Stardew Valley and may not work properly on PC 1.6.15.\n\n• %@\n\nInstall anyway?", @"Mod này có dấu hiệu dành riêng cho bản Mobile/Android nên có thể lỗi trên PC 1.6.15.\n\n• %@\n\nVẫn cài đặt?"), detail];
        UIAlertController *a = [UIAlertController alertControllerWithTitle:SDVL(@"Mobile Mod Warning", @"Cảnh báo Mod bản Mobile") message:msg preferredStyle:UIAlertControllerStyleAlert];
        [a addAction:[UIAlertAction actionWithTitle:SDVL(@"Cancel", @"Hủy") style:UIAlertActionStyleCancel handler:nil]];
        [a addAction:[UIAlertAction actionWithTitle:SDVL(@"Install Anyway", @"Vẫn cài đặt") style:UIAlertActionStyleDestructive handler:^(UIAlertAction *ac) {
            (void)ac;
            [self performApply];
        }]];
        [self presentSafely:a];
        return;
    }
    [self performApply];
}

-(void)performApply {
    NSString *batchLabel = (_stagedFiles.count == 1)
        ? _stagedFiles.firstObject
        : [NSString stringWithFormat:SDVL(@"%lu packages (%@…)", @"%lu gói (%@…)"), (unsigned long)_stagedFiles.count, _stagedFiles.firstObject ?: @"Mods"];
    __block NSUInteger written = 0;
    [self work:SDVL(@"Backing up & installing mods…", @"Đang sao lưu và cài mod…") action:^{
        [self access:YES block:^(NSURL *r) {
            NSDictionary *p = plan(r.path, self->_stage, self->_prefs, self->_translations, self->_stagedFiles);
            written = installBatch(r, self->_stage, p[@"map"], p[@"obsoleteDisabled"], batchLabel);
            syncContentPackLocaleFallbacks(r.path);
            self->_plan = nil;
            [self->_stagedFiles removeAllObjects];
            self->_nextPkgIdx = 0;
            sdvRemoveItemQuiet(self->_stage);
            [self scan:r];
        }];
    } done:^{
        self->_message = (written > 0)
            ? [NSString stringWithFormat:SDVL(@"Installed %@ (%lu files)! Reopen %@ to load.", @"Đã cài xong %@ (%lu tệp)! Mở lại %@ để nạp mod."), batchLabel, (unsigned long)written, sdvAppDisplayName()]
            : [NSString stringWithFormat:SDVL(@"%@ is already up to date.", @"%@ đã giống hệt bản hiện có."), batchLabel];
        self->_messageIsError = NO;
        [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeSuccess];
        [self renderAll:YES];
    }];
}

-(void)askUndo {
    UIAlertController *a = [UIAlertController alertControllerWithTitle:SDVL(@"Undo Last Install?", @"Hoàn tác lần cài gần nhất?") message:_last preferredStyle:UIAlertControllerStyleAlert];
    [a addAction:[UIAlertAction actionWithTitle:SDVL(@"Keep", @"Giữ nguyên") style:UIAlertActionStyleCancel handler:nil]];
    [a addAction:[UIAlertAction actionWithTitle:SDVL(@"Undo", @"Hoàn tác") style:UIAlertActionStyleDestructive handler:^(UIAlertAction *ac) { (void)ac; [self runUndo]; }]];
    [self presentSafely:a];
}

-(void)runUndo {
    __block NSString *doneName = nil;
    [self work:SDVL(@"Restoring backup…", @"Đang khôi phục bản sao lưu…") action:^{
        [self access:YES block:^(NSURL *r) {
            NSString *h = latest(r);
            if (h) {
                doneName = journal(h)[@"name"];
                restore(r, h);
            }
            [self scan:r];
        }];
    } done:^{
        self->_message = [NSString stringWithFormat:SDVL(@"Undid %@.", @"Đã hoàn tác %@."), doneName ?: @"mod"];
        self->_messageIsError = NO;
        [self renderAll:NO];
    }];
}
@end

#ifndef GARDEN_IN_GAME
@interface App : UIResponder <UIApplicationDelegate>
@property(strong) UIWindow *window;
@end
@implementation App
-(BOOL)application:(UIApplication *)a didFinishLaunchingWithOptions:(NSDictionary *)o {
    UIWindowScene *ws = nil;
    for (UIScene *s in UIApplication.sharedApplication.connectedScenes) {
        if ([s isKindOfClass:UIWindowScene.class]) { ws = (UIWindowScene *)s; break; }
    }
    self.window = ws ? [[UIWindow alloc] initWithWindowScene:ws] : [[UIWindow alloc] initWithFrame:CGRectMake(0, 0, 812, 375)];
    self.window.rootViewController = [Home new];
    [self.window makeKeyAndVisible];
    return YES;
}
@end
int main(int argc, char *argv[]) { @autoreleasepool { return UIApplicationMain(argc, argv, nil, NSStringFromClass(App.class)); } }
#endif
