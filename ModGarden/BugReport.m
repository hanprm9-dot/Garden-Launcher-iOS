// Native Apple-style online bug reports with privacy-sanitized logs and up to three photos.
// Connects to admin's Cloudflare Worker bridge -> Discord Webhook (keeps Discord URL 100% secret on server!)
#import <sys/sysctl.h>
#import <PhotosUI/PhotosUI.h>
#import <UniformTypeIdentifiers/UniformTypeIdentifiers.h>

// Inject private endpoint/key at build time via -include sdv_bug_report_local.h or -DSDV_BUG_REPORT_ENDPOINT=...
// Public source defaults to empty string so no live Worker URL or client key is exposed on GitHub.
#ifndef SDV_BUG_REPORT_ENDPOINT
#define SDV_BUG_REPORT_ENDPOINT ""
#endif
#ifndef SDV_BUG_REPORT_CLIENT_KEY
#define SDV_BUG_REPORT_CLIENT_KEY ""
#endif
static NSString *const kSDVBugReportEndpoint  = @SDV_BUG_REPORT_ENDPOINT;
static NSString *const kSDVBugReportClientKey = @SDV_BUG_REPORT_CLIENT_KEY;
static NSString *const kSDVBugReportLastSentKey = @"sdv_bug_report_last_sent_ts";
static const NSTimeInterval kSDVBugReportCooldownSec = 60.0;
static const NSUInteger kSDVBugReportMaxMediaCount = 3;
static const unsigned long long kSDVBugReportMaxZipBytes         = 3900ULL * 1024ULL;               // <= 3.9 MiB (compatible with both 4 MiB & 7.5 MiB Worker limits)
static const unsigned long long kSDVBugReportMaxSingleMediaBytes = 7ULL * 1024ULL * 1024ULL + 512ULL * 1024ULL; // 7.5 MiB (7,864,320 B)
static const unsigned long long kSDVBugReportMaxTotalUploadBytes = 8ULL * 1024ULL * 1024ULL + 512ULL * 1024ULL; // 8.5 MiB (8,912,896 B)

static NSString *sdvHardwareModelId(void) {
    size_t sz = 0;
    sysctlbyname("hw.machine", NULL, &sz, NULL, 0);
    if (sz == 0 || sz > 64) return UIDevice.currentDevice.model ?: @"iPhone";
    char buf[65] = {0};
    if (sysctlbyname("hw.machine", buf, &sz, NULL, 0) == 0 && buf[0]) {
        return [NSString stringWithUTF8String:buf] ?: @"iPhone";
    }
    return UIDevice.currentDevice.model ?: @"iPhone";
}

static NSString *sdvControlModeDisplayName(NSInteger mode) {
    switch (mode) {
        case 2: return SDVL(@"2 Pixel Buttons", @"2 Nút Pixel");
        case 3: return SDVL(@"Tap-to-Move", @"Chạm đi (Tap-to-Move)");
        case 4: return SDVL(@"Hybrid", @"Kết hợp (Hybrid)");
        default: return SDVL(@"Invisible Joystick", @"Vô hình + 2 thanh dọc");
    }
}

static UIImage *sdvResizeImageMaxSide(UIImage *img, CGFloat maxSide) {
    if (!img) return nil;
    CGSize sz = img.size;
    CGFloat longest = MAX(sz.width, sz.height);
    if (longest <= 0.5) return img;
    CGFloat scale = (longest > maxSide) ? (maxSide / longest) : 1.0;
    CGSize target = CGSizeMake(MAX(1.0, floor(sz.width * scale)), MAX(1.0, floor(sz.height * scale)));
    UIGraphicsImageRendererFormat *fmt = [UIGraphicsImageRendererFormat defaultFormat];
    fmt.scale = 1.0;
    fmt.opaque = YES;
    UIGraphicsImageRenderer *r = [[UIGraphicsImageRenderer alloc] initWithSize:target format:fmt];
    return [r imageWithActions:^(UIGraphicsImageRendererContext *ctx) {
        (void)ctx;
        [img drawInRect:CGRectMake(0, 0, target.width, target.height)];
    }];
}

static NSString *sdvSafeAsciiMultipartFilename(NSString *raw, NSString *fallback) {
    NSString *src = raw.length ? raw : (fallback ?: @"attachment.bin");
    NSMutableString *out = [NSMutableString stringWithCapacity:src.length];
    for (NSUInteger i = 0; i < src.length && out.length < 64; i++) {
        unichar c = [src characterAtIndex:i];
        BOOL ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                  (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-';
        [out appendFormat:@"%C", (unichar)(ok ? c : '_')];
    }
    return out.length ? out : (fallback ?: @"attachment.bin");
}

// Masks iOS sandbox container UUIDs and private LAN IPs while keeping all SMAPI/.NET version strings & stack traces intact.
static NSString *sdvSanitizeLogForReport(NSString *raw) {
    if (!raw.length) return @"";
    static NSRegularExpression *reUuid = nil;
    static NSRegularExpression *reLanIp = nil;
    static dispatch_once_t once;
    dispatch_once(&once, ^{
        reUuid = [NSRegularExpression regularExpressionWithPattern:@"/Containers/Data/Application/[0-9A-Fa-f-]{36}" options:0 error:nil];
        reLanIp = [NSRegularExpression regularExpressionWithPattern:@"\\b(?:192\\.168\\.\\d{1,3}\\.\\d{1,3}|10\\.\\d{1,3}\\.\\d{1,3}\\.\\d{1,3}|172\\.(?:1[6-9]|2\\d|3[01])\\.\\d{1,3}\\.\\d{1,3})\\b" options:0 error:nil];
    });
    NSMutableString *s = [raw mutableCopy];
    if (reUuid) {
        [reUuid replaceMatchesInString:s options:0 range:NSMakeRange(0, s.length) withTemplate:@"/Containers/Data/Application/<APP_ID>"];
    }
    if (reLanIp) {
        [reLanIp replaceMatchesInString:s options:0 range:NSMakeRange(0, s.length) withTemplate:@"<LAN_IP>"];
    }
    return s;
}

static NSData *sdvReadTrimmedLogUtf8(NSString *path, NSUInteger maxBytes) {
    if (![fm() fileExistsAtPath:path]) return nil;
    NSData *raw = [NSData dataWithContentsOfFile:path options:NSDataReadingMappedIfSafe error:nil];
    if (!raw.length) return nil;
    NSString *text = nil;
    if (raw.length <= maxBytes) {
        text = sdvDecodeUtf8Slice(raw, NO, NO);
    } else {
        NSUInteger headLen = MIN((NSUInteger)24576, maxBytes / 4);
        NSUInteger tailLen = maxBytes - headLen;
        NSData *headD = [raw subdataWithRange:NSMakeRange(0, headLen)];
        NSData *tailD = [raw subdataWithRange:NSMakeRange(raw.length - tailLen, tailLen)];
        NSString *hs = sdvDecodeUtf8Slice(headD, NO, YES);
        NSString *ts = sdvDecodeUtf8Slice(tailD, YES, NO);
        NSUInteger skippedKb = (raw.length - headLen - tailLen) / 1024;
        text = [NSString stringWithFormat:@"%@\n\n... [trimmed %lu KB middle log for compact upload] ...\n\n%@",
            hs, (unsigned long)skippedKb, ts];
    }
    if (!text.length) return nil;
    NSString *cleanTxt = sdvSanitizeLogForReport(text);
    return [cleanTxt dataUsingEncoding:NSUTF8StringEncoding];
}

// Builds a compact, privacy-sanitized ErrorLogs.zip plus structured system metadata for online report or Share Sheet export.
static NSDictionary *sdvBuildBugReportBundle(NSString *docsPath) {
    NSString *ipaVer = NSBundle.mainBundle.infoDictionary[@"CFBundleShortVersionString"] ?: kSDVAppVersion;
    NSString *effVer = sdvEffectiveAppVersion();
    NSString *appVer = [effVer isEqualToString:ipaVer] ? ipaVer : [NSString stringWithFormat:@"%@ (IPA %@)", effVer, ipaVer];
    NSString *iosVer = UIDevice.currentDevice.systemVersion ?: @"?";
    NSString *hwModel = sdvHardwareModelId();
    const char *jitBuildEnv = getenv("GARDEN_JIT_BUILD");
    const char *jitActiveEnv = getenv("GARDEN_JIT_ACTIVE");
    const char *jitModeEnv = getenv("GARDEN_JIT_MODE");
    NSString *jitBuild = jitBuildEnv ? ([NSString stringWithUTF8String:jitBuildEnv] ?: @"0") : @"0";
    NSString *jitActive = jitActiveEnv ? ([NSString stringWithUTF8String:jitActiveEnv] ?: @"0") : @"0";
    NSString *jitMode = jitModeEnv ? ([NSString stringWithUTF8String:jitModeEnv] ?: @"0") : @"0";
    SDVRamSnapshot ram = [SDVRamMonitor.shared sample];
    NSString *ramInfo = [NSString stringWithFormat:@"Used %@ / Budget %@ (%.0f%%, Avail %@, Device %.1f GB)",
        sdvFmtMemMB(ram.usedBytes), sdvFmtMemMB(ram.budgetBytes), ram.usagePct,
        sdvFmtMemMB(ram.availBytes), (double)ram.deviceBytes / (1024.0 * 1024.0 * 1024.0)];

    SDVMobileCtrlConfig *mc = [SDVMobileCtrlConfig loadFromDocuments:docsPath];
    NSString *ctrlMode = mc.pureGamepadMode ? @"Pure Gamepad" : sdvControlModeDisplayName(mc.mode);

    NSArray<NSDictionary *> *catalog = docsPath.length ? (modCatalog(docsPath) ?: @[]) : @[];
    NSArray<NSDictionary *> *issues = docsPath.length ? (sdvDiagnoseMods(docsPath) ?: @[]) : @[];

    NSMutableArray<NSString *> *enabledLines = [NSMutableArray array];
    NSMutableArray<NSString *> *allModLines = [NSMutableArray array];
    for (NSDictionary *m in catalog) {
        BOOL en = [m[@"enabled"] boolValue];
        NSString *nm = m[@"name"] ?: m[@"topFolder"] ?: @"?";
        NSString *ver = m[@"version"] ?: @"";
        NSString *uid = m[@"uniqueID"] ?: @"";
        NSString *line = ver.length ? [NSString stringWithFormat:@"%@ (%@)", nm, ver] : nm;
        if (en) [enabledLines addObject:line];
        [allModLines addObject:[NSString stringWithFormat:@"[%@] %@ | ID=%@ | Folder=%@",
            en ? @"ON " : @"OFF", line, uid, m[@"topFolder"] ?: @""]];
    }
    NSString *modsShort = enabledLines.count ? sdvSanitizeLogForReport([enabledLines componentsJoinedByString:@"\n"]) : @"No enabled mods";
    if (modsShort.length > 900) modsShort = [sdvSafeTruncateUtf16(modsShort, 896) stringByAppendingString:@"\n..."];

    NSMutableArray<NSString *> *issueLines = [NSMutableArray array];
    for (NSDictionary *it in issues) {
        NSString *sev = [it[@"severity"] isEqualToString:@"error"] ? @"ERROR" : ([it[@"severity"] isEqualToString:@"info"] ? @"INFO" : @"WARN");
        NSString *cleanTitle = sdvSanitizeLogForReport(it[@"title"] ?: @"");
        NSString *cleanDetail = sdvSanitizeLogForReport(it[@"detail"] ?: @"");
        [issueLines addObject:[NSString stringWithFormat:@"[%@] %@: %@", sev, cleanTitle, cleanDetail]];
    }
    NSString *issueShort = issueLines.count ? sdvSanitizeLogForReport([issueLines componentsJoinedByString:@"\n"]) : @"";
    if (issueShort.length > 850) issueShort = [sdvSafeTruncateUtf16(issueShort, 846) stringByAppendingString:@"\n..."];

    NSString *vid = UIDevice.currentDevice.identifierForVendor.UUIDString ?: hwModel;
    NSString *devHash = [hashData([vid dataUsingEncoding:NSUTF8StringEncoding]) substringToIndex:16];

    NSMutableString *sysTxt = [NSMutableString string];
    [sysTxt appendFormat:@"Garden Launcher iOS Bug Report Diagnostics\n"];
    [sysTxt appendFormat:@"==========================================\n"];
    [sysTxt appendFormat:@"Timestamp   : %@\n", NSDate.date];
    [sysTxt appendFormat:@"App Version : %@\n", appVer];
    [sysTxt appendFormat:@"Device      : %@\n", hwModel];
    [sysTxt appendFormat:@"iOS Version : %@\n", iosVer];
    [sysTxt appendFormat:@"GARDEN_JIT_BUILD : %@\nGARDEN_JIT_ACTIVE: %@\nGARDEN_JIT_MODE  : %@\n", jitBuild, jitActive, jitMode];
    [sysTxt appendFormat:@"RAM         : %@\n", ramInfo];
    NSString *ecoFpsStr = (mc.batterySaverFpsMode == 1) ? @"30" : ((mc.batterySaverFpsMode == 2) ? @"45" : @"60");
    [sysTxt appendFormat:@"Control Mode: %@ (VerticalTB=%d, AutoTool=%d, AutoAttack=%d, EcoFPS=%@, ReduceWeather=%d)\n",
        ctrlMode, mc.verticalToolbar ? 1 : 0, mc.autoTool ? 1 : 0, mc.autoAttack ? 1 : 0,
        ecoFpsStr, mc.reduceWeather ? 1 : 0];
    [sysTxt appendFormat:@"\nInstalled Mods (%lu enabled / %lu total):\n", (unsigned long)enabledLines.count, (unsigned long)allModLines.count];
    for (NSString *ml in allModLines) [sysTxt appendFormat:@"  %@\n", ml];
    if (issueLines.count) {
        [sysTxt appendFormat:@"\nMod Diagnostics (%lu):\n", (unsigned long)issueLines.count];
        for (NSString *il in issueLines) [sysTxt appendFormat:@"  %@\n", il];
    }

    NSString *tmpDir = NSTemporaryDirectory();
    NSDate *nowSweep = NSDate.date;
    for (NSString *fn in ([fm() contentsOfDirectoryAtPath:tmpDir error:nil] ?: @[])) {
        if ([fn hasPrefix:@"GardenLauncher-ErrorLogs"] && [fn hasSuffix:@".zip"]) {
            NSString *oldP = join(tmpDir, fn);
            NSDate *mdt = [fm() attributesOfItemAtPath:oldP error:nil][NSFileModificationDate];
            if (mdt && [nowSweep timeIntervalSinceDate:mdt] > 600.0) {
                [fm() removeItemAtPath:oldP error:nil];
            }
        }
    }
    NSString *zipPath = join(tmpDir, [NSString stringWithFormat:@"GardenLauncher-ErrorLogs-%@.zip", NSUUID.UUID.UUIDString]);
    [fm() removeItemAtPath:zipPath error:nil];

    NSUInteger fileCount = 0;
    mz_zip_archive z = {0};
    if (mz_zip_writer_init_file(&z, zipPath.fileSystemRepresentation, 0)) {
        NSString *cleanSysTxt = sdvSanitizeLogForReport(sysTxt);
        NSData *sysData = [cleanSysTxt dataUsingEncoding:NSUTF8StringEncoding];
        if (sysData.length && mz_zip_writer_add_mem(&z, "system-summary.txt", sysData.bytes, sysData.length, MZ_DEFAULT_COMPRESSION)) {
            fileCount++;
        }

        NSString *errDir = docsPath.length ? join(docsPath, @"ErrorLogs") : @"";
        NSArray<NSArray *> *logSpecs = @[
            @[@"SMAPI-latest.txt",             @(768 * 1024)],
            @[@"SMAPI-previous.txt",           @(384 * 1024)],
            @[@"engine-latest.log",            @(512 * 1024)],
            @[@"jit-status.log",               @(128 * 1024)],
            @[@"harmony-status.log",           @(64 * 1024)],
            @[@"shader-diag.log",              @(256 * 1024)],
            @[@"ram-diag.log",                 @(256 * 1024)],
            @[@"ram-monitor.log",              @(256 * 1024)],
            @[@"ram-monitor-previous.log",     @(128 * 1024)],
            @[@"launcher-boot.log",            @(256 * 1024)],
            @[@"launcher-boot-previous.log",   @(128 * 1024)],
            @[@"audio-diag.log",               @(128 * 1024)],
            @[@"native-crash.log",             @(256 * 1024)],
            @[@"crash-latest.log",             @(256 * 1024)],
            @[@"crash-previous.log",           @(256 * 1024)]
        ];
        if (errDir.length && dir(errDir)) {
            for (NSArray *spec in logSpecs) {
                NSString *fn = spec[0];
                NSUInteger cap = [spec[1] unsignedIntegerValue];
                NSData *d = sdvReadTrimmedLogUtf8(join(errDir, fn), cap);
                if (d.length && mz_zip_writer_add_mem(&z, fn.UTF8String, d.bytes, d.length, MZ_DEFAULT_COMPRESSION)) {
                    fileCount++;
                }
            }
        }
        mz_zip_writer_finalize_archive(&z);
        mz_zip_writer_end(&z);
    }

    NSDictionary *attrs = [fm() attributesOfItemAtPath:zipPath error:nil];
    unsigned long long zipBytes = [attrs[NSFileSize] unsignedLongLongValue];
    NSURL *zipUrl = (zipBytes > 0) ? [NSURL fileURLWithPath:zipPath] : nil;

    return @{
        @"url": zipUrl ?: NSNull.null,
        @"bytes": @(zipBytes),
        @"fileCount": @(fileCount),
        @"appVersion": appVer,
        @"iosVersion": iosVer,
        @"device": hwModel,
        @"jitBuild": jitBuild,
        @"jitActive": jitActive,
        @"jitMode": jitMode,
        @"enabledModCount": [NSString stringWithFormat:@"%lu", (unsigned long)enabledLines.count],
        @"ramInfo": ramInfo,
        @"controlMode": ctrlMode,
        @"modCount": [NSString stringWithFormat:@"%lu/%lu", (unsigned long)enabledLines.count, (unsigned long)allModLines.count],
        @"modsSummary": modsShort,
        @"issueSummary": issueShort,
        @"deviceHash": devHash
    };
}

static NSData *sdvBuildMultipartBody(
    NSDictionary<NSString *, NSString *> *fields,
    NSData *zipData,
    NSString *zipFilename,
    NSArray<NSDictionary *> *mediaItems,
    NSString *boundary
) {
    NSMutableData *body = [NSMutableData data];
    NSString *crlf = @"\r\n";
    for (NSString *k in [fields.allKeys sortedArrayUsingSelector:@selector(compare:)]) {
        NSString *v = fields[k] ?: @"";
        [body appendData:[[NSString stringWithFormat:@"--%@%@", boundary, crlf] dataUsingEncoding:NSUTF8StringEncoding]];
        [body appendData:[[NSString stringWithFormat:@"Content-Disposition: form-data; name=\"%@\"%@%@", k, crlf, crlf] dataUsingEncoding:NSUTF8StringEncoding]];
        NSData *valData = [v dataUsingEncoding:NSUTF8StringEncoding allowLossyConversion:YES] ?: [NSData data];
        [body appendData:valData];
        [body appendData:[crlf dataUsingEncoding:NSUTF8StringEncoding]];
    }
    if (zipData.length) {
        [body appendData:[[NSString stringWithFormat:@"--%@%@", boundary, crlf] dataUsingEncoding:NSUTF8StringEncoding]];
        [body appendData:[[NSString stringWithFormat:@"Content-Disposition: form-data; name=\"file\"; filename=\"%@\"%@", zipFilename ?: @"ErrorLogs.zip", crlf] dataUsingEncoding:NSUTF8StringEncoding]];
        [body appendData:[[NSString stringWithFormat:@"Content-Type: application/zip%@%@", crlf, crlf] dataUsingEncoding:NSUTF8StringEncoding]];
        [body appendData:zipData];
        [body appendData:[crlf dataUsingEncoding:NSUTF8StringEncoding]];
    }
    for (NSUInteger i = 0; i < mediaItems.count && i < kSDVBugReportMaxMediaCount; i++) {
        NSDictionary *item = mediaItems[i];
        NSData *md = item[@"data"];
        if (!md.length) continue;
        NSString *fn = sdvSafeAsciiMultipartFilename(item[@"name"], [NSString stringWithFormat:@"media_%lu.bin", (unsigned long)(i + 1)]);
        NSString *mime = item[@"mime"] ?: @"application/octet-stream";
        [body appendData:[[NSString stringWithFormat:@"--%@%@", boundary, crlf] dataUsingEncoding:NSUTF8StringEncoding]];
        [body appendData:[[NSString stringWithFormat:@"Content-Disposition: form-data; name=\"media%lu\"; filename=\"%@\"%@", (unsigned long)i, fn, crlf] dataUsingEncoding:NSUTF8StringEncoding]];
        [body appendData:[[NSString stringWithFormat:@"Content-Type: %@%@%@", mime, crlf, crlf] dataUsingEncoding:NSUTF8StringEncoding]];
        [body appendData:md];
        [body appendData:[crlf dataUsingEncoding:NSUTF8StringEncoding]];
    }
    [body appendData:[[NSString stringWithFormat:@"--%@--%@", boundary, crlf] dataUsingEncoding:NSUTF8StringEncoding]];
    return body;
}

@interface SDVBugSplitStackView : UIStackView
@property(nonatomic, weak) UIView *leftCol;
@property(nonatomic, weak) UIView *rightCol;
@property(nonatomic, strong) NSLayoutConstraint *ratioConstraint;
@end

@implementation SDVBugSplitStackView
-(void)layoutSubviews {
    CGFloat w = self.bounds.size.width;
    if (w > 20.0) {
        BOOL twoCol = (w >= 540.0);
        UILayoutConstraintAxis want = twoCol ? UILayoutConstraintAxisHorizontal : UILayoutConstraintAxisVertical;
        if (self.axis != want) {
            self.axis = want;
            self.alignment = twoCol ? UIStackViewAlignmentTop : UIStackViewAlignmentFill;
            self.ratioConstraint.active = twoCol;
        }
    }
    [super layoutSubviews];
}
@end

@interface SDVBugReportViewController : UIViewController <UITextViewDelegate, UITextFieldDelegate, PHPickerViewControllerDelegate, UIDocumentPickerDelegate>
@property(nonatomic, copy) NSString *docsPath;
@property(nonatomic, assign) BOOL embeddedInTab;
-(void)refreshBundleIfNeeded;
-(void)applyCurrentLanguage;
@end

@implementation SDVBugReportViewController {
    UIScrollView *_scroll;
    NSArray<NSString *> *_categories;
    NSArray<NSString *> *_catIcons;
    NSArray<UIColor *> *_catColors;
    NSMutableArray<SDVAppleButton *> *_catBtns;
    NSInteger _selectedCat;
    UITextView *_descView;
    UILabel *_descPlaceholder;
    UILabel *_charCountLbl;
    UITextField *_contactField;
    NSMutableArray<NSDictionary *> *_mediaItems; // @{@"name", @"mime", @"data", @"thumb"}
    NSUInteger _mediaSeq;
    NSInteger _pendingMediaLoads;
    UIStackView *_mediaGridRow;
    UILabel *_mediaHintLbl;
    SDVAppleButton *_addMediaBtn;
    UISwitch *_attachSwitch;
    UILabel *_zipStatusLbl;
    UILabel *_sysInfoLbl;
    UILabel *_topDiagPill;
    SDVAppleButton *_sendBtn;
    SDVAppleButton *_shareBtn;
    UIView *_footerBar;
    UIActivityIndicatorView *_spinner;
    NSDictionary *_bundle;
    CFTimeInterval _bundleBuiltAt;
    BOOL _sending;
    BOOL _observersAdded;
}

@synthesize docsPath = _docsPath;

-(void)setDocsPath:(NSString *)docsPath {
    if (_docsPath == docsPath || [_docsPath isEqualToString:docsPath]) return;
    _docsPath = [docsPath copy];
    _bundle = nil;
    _bundleBuiltAt = 0;
}

-(UIInterfaceOrientationMask)supportedInterfaceOrientations { return UIInterfaceOrientationMaskLandscape; }

-(void)dealloc {
    [NSNotificationCenter.defaultCenter removeObserver:self];
}

-(void)viewDidLoad {
    [super viewDidLoad];
    _selectedCat = 0;
    _catBtns = [NSMutableArray array];
    _mediaItems = [NSMutableArray array];
    [self buildBugReportUI];
    if (!_observersAdded) {
        _observersAdded = YES;
        [NSNotificationCenter.defaultCenter addObserver:self selector:@selector(kbWillShow:) name:UIKeyboardWillShowNotification object:nil];
        [NSNotificationCenter.defaultCenter addObserver:self selector:@selector(kbWillHide:) name:UIKeyboardWillHideNotification object:nil];
    }
    [self refreshBundleIfNeeded];
}

-(void)applyCurrentLanguage {
    if (!self.isViewLoaded) return;
    NSString *savedDesc = _descView.text ?: @"";
    NSString *savedContact = _contactField.text ?: @"";
    BOOL savedAttach = _attachSwitch ? _attachSwitch.isOn : YES;
    [self buildBugReportUI];
    _descView.text = savedDesc;
    [self textViewDidChange:_descView];
    _contactField.text = savedContact;
    _attachSwitch.on = savedAttach;
    [self rebuildMediaListUI];
    [self updateBundleStatusLabels];
}

-(void)updateBundleStatusLabels {
    if (!_bundle) {
        _zipStatusLbl.text = SDVL(@"Preparing sanitized log bundle…", @"Đang gom & ẩn danh tệp log lỗi…");
        _sysInfoLbl.text = SDVL(@"Collecting device diagnostics…", @"Đang thu thập thông tin thiết bị…");
        if (_topDiagPill) _topDiagPill.text = SDVL(@"  Scanning logs…  ", @"  Đang quét log…  ");
        return;
    }
    unsigned long long bytes = [_bundle[@"bytes"] unsignedLongLongValue];
    NSUInteger cnt = [_bundle[@"fileCount"] unsignedIntegerValue];
    _zipStatusLbl.text = (bytes > 0)
        ? [NSString stringWithFormat:SDVL(@"Ready · %lu logs · %@", @"Sẵn sàng · %lu log · %@"), (unsigned long)cnt, formatBytes(bytes)]
        : SDVL(@"No error logs yet (device & mod list will be sent)", @"Chưa có log lỗi (sẽ gửi thông tin máy & mod)");
    _sysInfoLbl.text = [NSString stringWithFormat:@"%@ · iOS %@ · v%@ · Mods %@ · %@",
        _bundle[@"device"], _bundle[@"iosVersion"], _bundle[@"appVersion"], _bundle[@"modCount"], _bundle[@"controlMode"]];
    if (_topDiagPill) {
        _topDiagPill.text = [NSString stringWithFormat:@"  %@ · iOS %@ · %@  ", _bundle[@"device"], _bundle[@"iosVersion"], formatBytes(bytes)];
    }
}

-(void)buildBugReportUI {
    for (UIView *sub in [self.view.subviews copy]) {
        [sub removeFromSuperview];
    }
    [_catBtns removeAllObjects];

    if (self.embeddedInTab) {
        self.view.backgroundColor = UIColor.clearColor;
    } else {
        self.view.backgroundColor = kBgCanvas;
    }

    _categories = @[
        SDVL(@"Crash", @"Văng game"),
        SDVL(@"Mod Conflict", @"Lỗi Mod"),
        SDVL(@"Controls", @"Điều khiển"),
        SDVL(@"Graphics", @"Đồ họa"),
        SDVL(@"Audio", @"Âm thanh"),
        SDVL(@"Save / Co-op", @"Save / Co-op")
    ];
    _catIcons = @[
        @"bolt.fill",
        @"puzzlepiece.extension.fill",
        @"gamecontroller.fill",
        @"sparkles",
        @"speaker.wave.2.fill",
        @"externaldrive.fill"
    ];
    _catColors = @[kTintRed, kTintOrange, kTintBlue, kTintPurple, kTintTeal, kTintGreen];

    UILayoutGuide *safe = self.view.safeAreaLayoutGuide;

    _spinner = [[UIActivityIndicatorView alloc] initWithActivityIndicatorStyle:UIActivityIndicatorViewStyleMedium];
    _spinner.hidesWhenStopped = YES;
    _spinner.translatesAutoresizingMaskIntoConstraints = NO;
    if (_sending || _pendingMediaLoads > 0) [_spinner startAnimating];

    UIVisualEffectView *bar = nil;
    if (!self.embeddedInTab) {
        bar = [[UIVisualEffectView alloc] initWithEffect:[UIBlurEffect effectWithStyle:UIBlurEffectStyleSystemChromeMaterial]];
        bar.translatesAutoresizingMaskIntoConstraints = NO;
        [self.view addSubview:bar];

        UIView *sep = mkHairline();
        [bar.contentView addSubview:sep];
        [NSLayoutConstraint activateConstraints:@[
            [sep.leadingAnchor constraintEqualToAnchor:bar.contentView.leadingAnchor],
            [sep.trailingAnchor constraintEqualToAnchor:bar.contentView.trailingAnchor],
            [sep.bottomAnchor constraintEqualToAnchor:bar.contentView.bottomAnchor]
        ]];

        UIButton *cancelBtn = [UIButton buttonWithType:UIButtonTypeSystem];
        [cancelBtn setTitle:SDVL(@"Close", @"Đóng") forState:UIControlStateNormal];
        cancelBtn.titleLabel.font = [UIFont systemFontOfSize:15 weight:UIFontWeightRegular];
        [cancelBtn addTarget:self action:@selector(dismissSelf) forControlEvents:UIControlEventTouchUpInside];
        cancelBtn.translatesAutoresizingMaskIntoConstraints = NO;

        UILabel *titleLbl = mkLabel(SDVL(@"Bug Report", @"Báo lỗi"), 16.5, UIFontWeightSemibold, kInkPrimary);
        titleLbl.textAlignment = NSTextAlignmentCenter;

        UIStackView *barRow = mkHStack(8);
        [barRow addArrangedSubview:cancelBtn];
        [barRow addArrangedSubview:[UIView new]];
        [barRow addArrangedSubview:titleLbl];
        [barRow addArrangedSubview:[UIView new]];
        [barRow addArrangedSubview:_spinner];
        [bar.contentView addSubview:barRow];
        pinInsets(barRow, bar.contentView, UIEdgeInsetsMake(0, 16, 0, 16));
    }

    // ---- STICKY FROSTED BOTTOM ACTION BAR (always visible without scrolling!) ----
    UIVisualEffectView *footBlur = [[UIVisualEffectView alloc] initWithEffect:[UIBlurEffect effectWithStyle:UIBlurEffectStyleSystemChromeMaterial]];
    footBlur.translatesAutoresizingMaskIntoConstraints = NO;
    _footerBar = footBlur;
    [self.view addSubview:footBlur];

    UIView *footTopSep = mkHairline();
    footTopSep.backgroundColor = kSepColor;
    [footBlur.contentView addSubview:footTopSep];
    [NSLayoutConstraint activateConstraints:@[
        [footTopSep.leadingAnchor constraintEqualToAnchor:footBlur.contentView.leadingAnchor],
        [footTopSep.trailingAnchor constraintEqualToAnchor:footBlur.contentView.trailingAnchor],
        [footTopSep.topAnchor constraintEqualToAnchor:footBlur.contentView.topAnchor]
    ]];

    UIStackView *footRow = mkHStack(10);
    _sendBtn = mkIOSButton(SDVL(@"Send Bug Report Online", @"Gửi báo lỗi Online"), @"paperplane.fill", kTintBlue, UIColor.whiteColor, 14.0, UIEdgeInsetsMake(10, 16, 10, 16));
    [_sendBtn addTarget:self action:@selector(sendReportTapped) forControlEvents:UIControlEventTouchUpInside];

    SDVAppleButton *discordHelpBtn = mkIOSButton(SDVL(@"Discord Support", @"Hỗ trợ Discord"), @"bubble.left.and.bubble.right.fill", rgba(0x5865F2, 0.16), rgb(0x5865F2), 13.0, UIEdgeInsetsMake(10, 13, 10, 13));
    [discordHelpBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
    [discordHelpBtn addTarget:self action:@selector(openDiscordSupportTapped) forControlEvents:UIControlEventTouchUpInside];

    [footRow addArrangedSubview:_sendBtn];
    [footRow addArrangedSubview:discordHelpBtn];
    [footBlur.contentView addSubview:footRow];
    pinInsets(footRow, footBlur.contentView, UIEdgeInsetsMake(8, 16, 10, 16));

    // ---- MAIN SCROLL BODY ----
    _scroll = [UIScrollView new];
    _scroll.backgroundColor = UIColor.clearColor;
    _scroll.alwaysBounceVertical = YES;
    _scroll.keyboardDismissMode = UIScrollViewKeyboardDismissModeInteractive;
    _scroll.translatesAutoresizingMaskIntoConstraints = NO;
    [self.view addSubview:_scroll];

    UITapGestureRecognizer *tapDismiss = [[UITapGestureRecognizer alloc] initWithTarget:self action:@selector(endEditingNow)];
    tapDismiss.cancelsTouchesInView = NO;
    [_scroll addGestureRecognizer:tapDismiss];

    UIStackView *pane = mkVStack(10);
    pane.translatesAutoresizingMaskIntoConstraints = NO;
    [_scroll addSubview:pane];

    if (bar) {
        [NSLayoutConstraint activateConstraints:@[
            [bar.leadingAnchor constraintEqualToAnchor:self.view.leadingAnchor],
            [bar.trailingAnchor constraintEqualToAnchor:self.view.trailingAnchor],
            [bar.topAnchor constraintEqualToAnchor:self.view.topAnchor],
            [bar.bottomAnchor constraintEqualToAnchor:safe.topAnchor constant:44],

            [_scroll.leadingAnchor constraintEqualToAnchor:safe.leadingAnchor],
            [_scroll.trailingAnchor constraintEqualToAnchor:safe.trailingAnchor],
            [_scroll.topAnchor constraintEqualToAnchor:bar.bottomAnchor],
            [_scroll.bottomAnchor constraintEqualToAnchor:footBlur.topAnchor],

            [footBlur.leadingAnchor constraintEqualToAnchor:self.view.leadingAnchor],
            [footBlur.trailingAnchor constraintEqualToAnchor:self.view.trailingAnchor],
            [footBlur.bottomAnchor constraintEqualToAnchor:self.view.bottomAnchor],
            [footBlur.topAnchor constraintEqualToAnchor:safe.bottomAnchor constant:-58]
        ]];
    } else {
        [NSLayoutConstraint activateConstraints:@[
            [_scroll.leadingAnchor constraintEqualToAnchor:self.view.leadingAnchor],
            [_scroll.trailingAnchor constraintEqualToAnchor:self.view.trailingAnchor],
            [_scroll.topAnchor constraintEqualToAnchor:self.view.topAnchor],
            [_scroll.bottomAnchor constraintEqualToAnchor:footBlur.topAnchor],

            [footBlur.leadingAnchor constraintEqualToAnchor:self.view.leadingAnchor],
            [footBlur.trailingAnchor constraintEqualToAnchor:self.view.trailingAnchor],
            [footBlur.bottomAnchor constraintEqualToAnchor:self.view.bottomAnchor]
        ]];

        // 1-Line Compact Top Status Strip
        UIStackView *hdrRow = mkHStack(8);
        [hdrRow addArrangedSubview:mkAnimatedIconBadge(@"ladybug.fill", kTintRed, 30, SDVIconAnimWiggle)];
        [hdrRow addArrangedSubview:mkLabel(SDVL(@"Online Bug Report", @"Báo lỗi trực tuyến"), 14.5, UIFontWeightSemibold, kInkPrimary)];
        [hdrRow addArrangedSubview:mkFeatureInfoButton(
            SDVL(@"Privacy & Diagnostics", @"Quyền riêng tư & Chẩn đoán"),
            SDVL(@"Attach photos and ErrorLogs.zip directly to the support team. Your iOS container UUID and private LAN IP addresses are automatically masked before upload.",
                 @"Đính kèm ảnh & tệp nén ErrorLogs.zip gửi trực tiếp cho đội ngũ hỗ trợ. Mã thư mục ứng dụng iOS và địa chỉ IP mạng LAN được tự động ẩn danh trước khi gửi."),
            @"ladybug.fill", kTintRed)];
        [hdrRow addArrangedSubview:[UIView new]];
        _topDiagPill = mkBadgePill(SDVL(@"Scanning logs…", @"Đang quét log…"), kBgCardSubtle, kInkSecondary, 11.0);
        _topDiagPill.font = iosMonoDigits(11.0, UIFontWeightMedium);
        [hdrRow addArrangedSubview:_topDiagPill];
        [hdrRow addArrangedSubview:_spinner];
        [pane addArrangedSubview:mkGroupedCard(hdrRow, UIEdgeInsetsMake(9, 12, 9, 12))];
    }

    [NSLayoutConstraint activateConstraints:@[
        [pane.leadingAnchor constraintEqualToAnchor:_scroll.contentLayoutGuide.leadingAnchor constant:14],
        [pane.trailingAnchor constraintEqualToAnchor:_scroll.contentLayoutGuide.trailingAnchor constant:-14],
        [pane.topAnchor constraintEqualToAnchor:_scroll.contentLayoutGuide.topAnchor constant:10],
        [pane.bottomAnchor constraintEqualToAnchor:_scroll.contentLayoutGuide.bottomAnchor constant:-14],
        [pane.widthAnchor constraintEqualToAnchor:_scroll.frameLayoutGuide.widthAnchor constant:-28]
    ]];

    // ---- 2-COLUMN LANDSCAPE SPLIT BODY (Left 58%: Issue Form | Right 42%: Media Grid + Diagnostics) ----
    SDVBugSplitStackView *split = [SDVBugSplitStackView new];
    split.axis = UILayoutConstraintAxisVertical;
    split.spacing = 12.0;
    split.alignment = UIStackViewAlignmentFill;

    UIStackView *leftCol = mkVStack(10);
    UIStackView *rightCol = mkVStack(10);
    leftCol.translatesAutoresizingMaskIntoConstraints = NO;
    rightCol.translatesAutoresizingMaskIntoConstraints = NO;

    // -- LEFT 1: Icon Category Chips (2 x 3) --
    UIStackView *catCard = mkVStack(7);
    [catCard addArrangedSubview:mkLabel(SDVL(@"ISSUE CATEGORY", @"LOẠI LỖI GẶP PHẢI"), 11.0, UIFontWeightBold, kInkSecondary)];
    for (NSInteger row = 0; row < 2; row++) {
        UIStackView *r = mkHStack(6);
        r.distribution = UIStackViewDistributionFillEqually;
        for (NSInteger col = 0; col < 3; col++) {
            NSInteger idx = row * 3 + col;
            SDVAppleButton *b = mkIOSButton(_categories[idx], _catIcons[idx], kBgCardSubtle, kInkPrimary, 12.0, UIEdgeInsetsMake(8, 6, 8, 6));
            b.tag = idx;
            b.layer.cornerRadius = 9.5;
            b.titleLabel.adjustsFontSizeToFitWidth = YES;
            b.titleLabel.minimumScaleFactor = 0.78;
            [b addTarget:self action:@selector(catTapped:) forControlEvents:UIControlEventTouchUpInside];
            [r addArrangedSubview:b];
            [_catBtns addObject:b];
        }
        [catCard addArrangedSubview:r];
    }
    [leftCol addArrangedSubview:mkGroupedCard(catCard, UIEdgeInsetsMake(10, 11, 10, 11))];
    [self refreshCategoryStyles];

    // -- LEFT 2: Taller Description Card + Contact Field --
    UIStackView *descCard = mkVStack(7);
    UIStackView *descHdr = mkHStack(6);
    [descHdr addArrangedSubview:mkLabel(SDVL(@"DESCRIPTION", @"MÔ TẢ CHI TIẾT"), 11.0, UIFontWeightBold, kInkSecondary)];
    [descHdr addArrangedSubview:[UIView new]];
    _charCountLbl = mkLabel(@"0 / 2000", 11.0, UIFontWeightMedium, kInkTertiary);
    _charCountLbl.font = iosMonoDigits(11.0, UIFontWeightMedium);
    [descHdr addArrangedSubview:_charCountLbl];
    [descCard addArrangedSubview:descHdr];

    UIView *tvWrap = [UIView new];
    tvWrap.backgroundColor = kBgCardSubtle;
    tvWrap.layer.cornerRadius = 10;
    tvWrap.layer.borderWidth = 0.5;
    tvWrap.layer.borderColor = kSepColor.CGColor;
    tvWrap.translatesAutoresizingMaskIntoConstraints = NO;
    [tvWrap.heightAnchor constraintEqualToConstant:104].active = YES;

    _descView = [UITextView new];
    _descView.backgroundColor = UIColor.clearColor;
    _descView.font = [UIFont systemFontOfSize:13.5 weight:UIFontWeightRegular];
    _descView.textColor = kInkPrimary;
    _descView.delegate = self;
    _descView.textContainerInset = UIEdgeInsetsMake(8, 6, 8, 6);
    _descView.translatesAutoresizingMaskIntoConstraints = NO;
    [tvWrap addSubview:_descView];
    pinAll(_descView, tvWrap, 0);

    _descPlaceholder = mkLabel(SDVL(@"Describe when the issue happens, steps to reproduce, or installed mods (min 8 chars)…", @"Ghi rõ lỗi xảy ra lúc nào, bước tái hiện hoặc mod đang dùng (tối thiểu 8 ký tự)…"), 12.5, UIFontWeightRegular, kInkTertiary);
    _descPlaceholder.translatesAutoresizingMaskIntoConstraints = NO;
    _descPlaceholder.lineBreakMode = NSLineBreakByWordWrapping;
    _descPlaceholder.userInteractionEnabled = NO;
    [tvWrap addSubview:_descPlaceholder];
    [NSLayoutConstraint activateConstraints:@[
        [_descPlaceholder.leadingAnchor constraintEqualToAnchor:tvWrap.leadingAnchor constant:11],
        [_descPlaceholder.trailingAnchor constraintEqualToAnchor:tvWrap.trailingAnchor constant:-11],
        [_descPlaceholder.topAnchor constraintEqualToAnchor:tvWrap.topAnchor constant:8]
    ]];
    [descCard addArrangedSubview:tvWrap];

    // Contact row embedded cleanly below description
    UIView *cfWrap = [UIView new];
    cfWrap.backgroundColor = kBgCardSubtle;
    cfWrap.layer.cornerRadius = 9.5;
    cfWrap.layer.cornerCurve = kCACornerCurveContinuous;
    UIStackView *cfRow = mkHStack(7);
    UIImageView *cfIc = [[UIImageView alloc] initWithImage:sfIcon(@"at", 13.5, UIImageSymbolWeightSemibold)];
    cfIc.tintColor = kInkTertiary;
    [cfIc setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
    _contactField = [UITextField new];
    _contactField.font = [UIFont systemFontOfSize:13.0 weight:UIFontWeightRegular];
    _contactField.textColor = kInkPrimary;
    _contactField.placeholder = SDVL(@"Contact (Optional): Discord / GitHub / Email", @"Liên hệ (tùy chọn): Discord / GitHub / Email");
    _contactField.clearButtonMode = UITextFieldViewModeWhileEditing;
    _contactField.returnKeyType = UIReturnKeyDone;
    _contactField.delegate = self;
    [cfRow addArrangedSubview:cfIc];
    [cfRow addArrangedSubview:_contactField];
    [cfWrap addSubview:cfRow];
    pinInsets(cfRow, cfWrap, UIEdgeInsetsMake(8, 10, 8, 10));
    [descCard addArrangedSubview:cfWrap];

    [leftCol addArrangedSubview:mkGroupedCard(descCard, UIEdgeInsetsMake(10, 11, 10, 11))];

    // -- RIGHT 1: Four-photo thumbnail grid --
    UIStackView *mediaCard = mkVStack(8);
    UIStackView *mediaHdr = mkHStack(7);
    [mediaHdr addArrangedSubview:mkAnimatedIconBadge(@"photo.on.rectangle.angled", kTintPurple, 26, SDVIconAnimSparkle)];
    UIStackView *mediaTxt = mkVStack(1.0);
    UIStackView *mTitleRow = mkHStack(4);
    [mTitleRow addArrangedSubview:mkLabel(SDVL(@"Photos", @"Ảnh"), 13.0, UIFontWeightSemibold, kInkPrimary)];
    [mTitleRow addArrangedSubview:mkFeatureInfoButton(
        SDVL(@"Photo Attachments", @"Ảnh đính kèm"),
        SDVL(@"Attach up to 3 photos (≤ 7.5 MB each). Images are automatically compressed to JPEG.",
             @"Tối đa 3 ảnh (≤ 7.5 MB mỗi ảnh). Ảnh được tự động nén thành JPEG."),
        @"photo.on.rectangle.angled", kTintPurple)];
    [mTitleRow addArrangedSubview:[UIView new]];
    [mediaTxt addArrangedSubview:mTitleRow];
    _mediaHintLbl = mkLabel(SDVL(@"Up to 3 photos · ≤ 7.5 MB each", @"Tối đa 3 ảnh · ≤ 7.5 MB mỗi ảnh"), 11.0, UIFontWeightRegular, kInkSecondary);
    [mediaTxt addArrangedSubview:_mediaHintLbl];
    _addMediaBtn = mkIOSButton(SDVL(@"Add", @"Thêm"), @"plus.circle.fill", [kTintPurple colorWithAlphaComponent:0.14], kTintPurple, 12.0, UIEdgeInsetsMake(6, 9, 6, 9));
    [_addMediaBtn setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
    [_addMediaBtn addTarget:self action:@selector(addMediaTapped:) forControlEvents:UIControlEventTouchUpInside];
    [mediaHdr addArrangedSubview:mediaTxt];
    [mediaHdr addArrangedSubview:_addMediaBtn];
    [mediaCard addArrangedSubview:mediaHdr];

    _mediaGridRow = mkHStack(7);
    _mediaGridRow.translatesAutoresizingMaskIntoConstraints = NO;
    _mediaGridRow.distribution = UIStackViewDistributionFillEqually;
    _mediaGridRow.alignment = UIStackViewAlignmentFill;
    [_mediaGridRow.heightAnchor constraintEqualToConstant:78.0].active = YES;
    [mediaCard addArrangedSubview:_mediaGridRow];
    [rightCol addArrangedSubview:mkGroupedCard(mediaCard, UIEdgeInsetsMake(10, 11, 10, 11))];

    // -- RIGHT 2: Diagnostics & ErrorLogs.zip Card --
    UIStackView *diagCard = mkVStack(8);
    UIStackView *logRow = mkHStack(8);
    [logRow addArrangedSubview:mkAnimatedIconBadge(@"doc.zipper", kTintOrange, 26, SDVIconAnimBreathe)];
    UIStackView *logTxt = mkVStack(1.0);
    [logTxt addArrangedSubview:mkLabel(SDVL(@"Attach ErrorLogs.zip", @"Đính kèm ErrorLogs.zip"), 13.0, UIFontWeightSemibold, kInkPrimary)];
    _zipStatusLbl = mkLabel(SDVL(@"Preparing sanitized log bundle…", @"Đang gom & ẩn danh tệp log…"), 11.0, UIFontWeightRegular, kInkSecondary);
    [logTxt addArrangedSubview:_zipStatusLbl];
    _attachSwitch = [UISwitch new];
    _attachSwitch.on = YES;
    _attachSwitch.onTintColor = kTintGreen;
    _attachSwitch.transform = CGAffineTransformMakeScale(0.84, 0.84);
    [_attachSwitch setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
    [logRow addArrangedSubview:logTxt];
    [logRow addArrangedSubview:_attachSwitch];
    [diagCard addArrangedSubview:logRow];

    [diagCard addArrangedSubview:mkHairline()];

    _sysInfoLbl = mkLabel(SDVL(@"Collecting device diagnostics…", @"Đang thu thập thông tin thiết bị…"), 11.0, UIFontWeightRegular, kInkSecondary);
    _sysInfoLbl.font = iosMonoDigits(11.0, UIFontWeightRegular);
    [diagCard addArrangedSubview:_sysInfoLbl];

    _shareBtn = mkIOSButton(SDVL(@"Export ErrorLogs.zip", @"Xuất ErrorLogs.zip"), @"square.and.arrow.up", kBgCardSubtle, kInkPrimary, 12.5, UIEdgeInsetsMake(8, 10, 8, 10));
    [_shareBtn addTarget:self action:@selector(shareZipTapped:) forControlEvents:UIControlEventTouchUpInside];
    [diagCard addArrangedSubview:_shareBtn];

    [rightCol addArrangedSubview:mkGroupedCard(diagCard, UIEdgeInsetsMake(10, 11, 10, 11))];

    [split addArrangedSubview:leftCol];
    [split addArrangedSubview:rightCol];
    split.leftCol = leftCol;
    split.rightCol = rightCol;
    split.ratioConstraint = [leftCol.widthAnchor constraintEqualToAnchor:rightCol.widthAnchor multiplier:1.38];
    // Prefer the column ratio over intrinsic text widths when the split is horizontal.
    split.ratioConstraint.priority = UILayoutPriorityRequired - 1;
    [pane addArrangedSubview:split];

    [self rebuildMediaListUI];
}

-(void)refreshBundleIfNeeded {
    if (_sending) return;
    if (!self.isViewLoaded) return;
    CFTimeInterval now = CACurrentMediaTime();
    if (_bundle != nil && _bundleBuiltAt > 0 && (now - _bundleBuiltAt) < 15.0) {
        [self updateBundleStatusLabels];
        return;
    }
    NSString *docs = self.docsPath ?: @"";
    _zipStatusLbl.text = SDVL(@"Preparing sanitized log bundle…", @"Đang gom & ẩn danh tệp nhật ký lỗi…");
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED, 0), ^{
        NSDictionary *b = sdvBuildBugReportBundle(docs);
        dispatch_async(dispatch_get_main_queue(), ^{
            if (![(self.docsPath ?: @"") isEqualToString:docs]) return;
            self->_bundle = b;
            self->_bundleBuiltAt = CACurrentMediaTime();
            [self updateBundleStatusLabels];
        });
    });
}

-(void)kbWillShow:(NSNotification *)n {
    CGRect screenFr = [n.userInfo[UIKeyboardFrameEndUserInfoKey] CGRectValue];
    CGRect localFr = [self.view convertRect:screenFr fromView:nil];
    CGFloat scrollBottom = CGRectGetMaxY(_scroll.frame);
    CGFloat overlap = MAX(0.0, scrollBottom - CGRectGetMinY(localFr));
    UIEdgeInsets ins = UIEdgeInsetsMake(0, 0, overlap > 1.0 ? (overlap + 14.0) : 0.0, 0);
    _scroll.contentInset = ins;
    _scroll.scrollIndicatorInsets = ins;
}
-(void)kbWillHide:(NSNotification *)n {
    (void)n;
    _scroll.contentInset = UIEdgeInsetsZero;
    _scroll.scrollIndicatorInsets = UIEdgeInsetsZero;
}
-(void)endEditingNow { [self.view endEditing:YES]; }
-(void)openDiscordSupportTapped {
    NSString *s = sdvDiscordInviteURL();
    if (!s.length) return;
    UIPasteboard.generalPasteboard.string = s;
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleMedium] impactOccurred];
    NSURL *u = [NSURL URLWithString:s];
    if (u) [UIApplication.sharedApplication openURL:u options:@{} completionHandler:nil];
}
-(void)dismissSelf {
    if (self.embeddedInTab) {
        _descView.text = @"";
        [self textViewDidChange:_descView];
        [_mediaItems removeAllObjects];
        _mediaSeq = 0;
        [self rebuildMediaListUI];
        _bundleBuiltAt = 0;
        [self refreshBundleIfNeeded];
        return;
    }
    [self dismissViewControllerAnimated:YES completion:nil];
}

-(void)refreshCategoryStyles {
    for (NSInteger i = 0; i < (NSInteger)_catBtns.count; i++) {
        SDVAppleButton *b = _catBtns[i];
        BOOL sel = (i == _selectedCat);
        UIColor *accent = (i < (NSInteger)_catColors.count) ? _catColors[i] : kTintBlue;
        b.backgroundColor = sel ? accent : kBgCardSubtle;
        b.tintColor = sel ? UIColor.whiteColor : accent;
        [b setTitleColor:(sel ? UIColor.whiteColor : kInkPrimary) forState:UIControlStateNormal];
        b.layer.borderWidth = sel ? 1.0 : 0.0;
        b.layer.borderColor = sel ? [UIColor colorWithWhite:1.0 alpha:0.35].CGColor : UIColor.clearColor.CGColor;
    }
}

-(void)catTapped:(UIButton *)btn {
    _selectedCat = btn.tag;
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    [self refreshCategoryStyles];
}

-(unsigned long long)totalMediaBytes {
    unsigned long long sum = 0;
    for (NSDictionary *it in _mediaItems) {
        sum += ((NSData *)it[@"data"]).length;
    }
    return sum;
}

-(void)rebuildMediaListUI {
    for (UIView *v in [_mediaGridRow.arrangedSubviews copy]) {
        [_mediaGridRow removeArrangedSubview:v];
        [v removeFromSuperview];
    }
    _addMediaBtn.enabled = (!_sending && _pendingMediaLoads == 0 && _mediaItems.count < kSDVBugReportMaxMediaCount);
    _addMediaBtn.alpha = _addMediaBtn.enabled ? 1.0 : 0.45;

    if (_mediaItems.count == 0) {
        _mediaHintLbl.text = SDVL(@"Up to 3 photos · ≤ 7.5 MB each", @"Tối đa 3 ảnh · ≤ 7.5 MB mỗi ảnh");
    } else {
        _mediaHintLbl.text = [NSString stringWithFormat:SDVL(@"%lu/%lu attached · %@", @"%lu/%lu tệp · %@"),
            (unsigned long)_mediaItems.count, (unsigned long)kSDVBugReportMaxMediaCount, formatBytes([self totalMediaBytes])];
    }

    for (NSUInteger i = 0; i < kSDVBugReportMaxMediaCount; i++) {
        if (i < _mediaItems.count) {
            NSDictionary *it = _mediaItems[i];
            UIView *tile = [UIView new];
            tile.backgroundColor = kBgCardSubtle;
            tile.layer.cornerRadius = 10.5;
            tile.layer.cornerCurve = kCACornerCurveContinuous;
            tile.layer.borderWidth = 0.8;
            tile.layer.borderColor = kSepColor.CGColor;
            tile.clipsToBounds = YES;

            UIImage *thumb = [it[@"thumb"] isKindOfClass:UIImage.class] ? it[@"thumb"] : nil;
            if (thumb) {
                UIImageView *iv = [[UIImageView alloc] initWithImage:thumb];
                iv.contentMode = UIViewContentModeScaleAspectFill;
                iv.clipsToBounds = YES;
                [tile addSubview:iv];
                pinAll(iv, tile, 0);
            } else {
                UIImageView *ph = [[UIImageView alloc] initWithImage:sfIcon(@"photo.fill", 24, UIImageSymbolWeightMedium)];
                ph.tintColor = kTintBlue;
                ph.translatesAutoresizingMaskIntoConstraints = NO;
                [tile addSubview:ph];
                [NSLayoutConstraint activateConstraints:@[
                    [ph.centerXAnchor constraintEqualToAnchor:tile.centerXAnchor],
                    [ph.centerYAnchor constraintEqualToAnchor:tile.centerYAnchor]
                ]];
            }

            // Photo size label
            NSData *d = it[@"data"];
            UILabel *szLbl = mkLabel(formatBytes(d.length), 9.5, UIFontWeightSemibold, UIColor.whiteColor);
            szLbl.backgroundColor = [UIColor colorWithWhite:0.0 alpha:0.56];
            szLbl.textAlignment = NSTextAlignmentCenter;
            szLbl.translatesAutoresizingMaskIntoConstraints = NO;
            [tile addSubview:szLbl];
            [NSLayoutConstraint activateConstraints:@[
                [szLbl.leadingAnchor constraintEqualToAnchor:tile.leadingAnchor],
                [szLbl.trailingAnchor constraintEqualToAnchor:tile.trailingAnchor],
                [szLbl.bottomAnchor constraintEqualToAnchor:tile.bottomAnchor],
                [szLbl.heightAnchor constraintEqualToConstant:17.0]
            ]];

            // Floating corner X remove button
            UIButton *rmBtn = [UIButton buttonWithType:UIButtonTypeCustom];
            rmBtn.backgroundColor = rgba(0xEF4444, 0.92);
            rmBtn.tintColor = UIColor.whiteColor;
            rmBtn.layer.cornerRadius = 10.5;
            rmBtn.tag = (NSInteger)i;
            [rmBtn setImage:sfIcon(@"xmark", 10.0, UIImageSymbolWeightBold) forState:UIControlStateNormal];
            [rmBtn addTarget:self action:@selector(removeMediaTapped:) forControlEvents:UIControlEventTouchUpInside];
            rmBtn.translatesAutoresizingMaskIntoConstraints = NO;
            [tile addSubview:rmBtn];
            [NSLayoutConstraint activateConstraints:@[
                [rmBtn.topAnchor constraintEqualToAnchor:tile.topAnchor constant:4.0],
                [rmBtn.trailingAnchor constraintEqualToAnchor:tile.trailingAnchor constant:-4.0],
                [rmBtn.widthAnchor constraintEqualToConstant:21.0],
                [rmBtn.heightAnchor constraintEqualToConstant:21.0]
            ]];

            [_mediaGridRow addArrangedSubview:tile];
        } else {
            // Empty interactive "+ Add" placeholder slot
            SDVAppleButton *slotBtn = [SDVAppleButton buttonWithType:UIButtonTypeCustom];
            slotBtn.backgroundColor = [kTintPurple colorWithAlphaComponent:(i == _mediaItems.count ? 0.09 : 0.04)];
            slotBtn.layer.cornerRadius = 10.5;
            slotBtn.layer.borderWidth = 1.0;
            slotBtn.layer.borderColor = [kTintPurple colorWithAlphaComponent:(i == _mediaItems.count ? 0.34 : 0.16)].CGColor;
            [slotBtn addTarget:self action:@selector(addMediaTapped:) forControlEvents:UIControlEventTouchUpInside];

            UIStackView *inner = mkVStack(3);
            inner.alignment = UIStackViewAlignmentCenter;
            inner.userInteractionEnabled = NO;
            UIImageView *plusIc = [[UIImageView alloc] initWithImage:sfIcon(@"plus.circle", 18.0, UIImageSymbolWeightMedium)];
            plusIc.tintColor = [kTintPurple colorWithAlphaComponent:(i == _mediaItems.count ? 0.85 : 0.42)];
            UILabel *plLbl = mkLabel(SDVL(@"Add", @"Thêm"), 10.0, UIFontWeightSemibold, [kTintPurple colorWithAlphaComponent:(i == _mediaItems.count ? 0.85 : 0.42)]);
            [inner addArrangedSubview:plusIc];
            [inner addArrangedSubview:plLbl];
            [slotBtn addSubview:inner];
            inner.translatesAutoresizingMaskIntoConstraints = NO;
            [NSLayoutConstraint activateConstraints:@[
                [inner.centerXAnchor constraintEqualToAnchor:slotBtn.centerXAnchor],
                [inner.centerYAnchor constraintEqualToAnchor:slotBtn.centerYAnchor]
            ]];
            [_mediaGridRow addArrangedSubview:slotBtn];
        }
    }
}

-(void)removeMediaTapped:(UIButton *)btn {
    NSInteger idx = btn.tag;
    if (idx < 0 || idx >= (NSInteger)_mediaItems.count) return;
    [_mediaItems removeObjectAtIndex:(NSUInteger)idx];
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    [self rebuildMediaListUI];
}

-(void)beginMediaLoad {
    _pendingMediaLoads++;
    _addMediaBtn.enabled = NO;
    [_spinner startAnimating];
}

-(void)endMediaLoad {
    if (_pendingMediaLoads > 0) _pendingMediaLoads--;
    if (_pendingMediaLoads == 0 && !_sending) {
        [_spinner stopAnimating];
        _addMediaBtn.enabled = (_mediaItems.count < kSDVBugReportMaxMediaCount);
    }
}

-(void)addMediaTapped:(UIButton *)sender {
    [self endEditingNow];
    if (_sending || _pendingMediaLoads > 0) return;
    if (_mediaItems.count >= kSDVBugReportMaxMediaCount) {
        [self showAlertTitle:SDVL(@"Maximum 3 Photos", @"Đã đủ 3 ảnh") msg:SDVL(@"Each report supports up to 3 photos. Remove one to attach another.", @"Mỗi báo lỗi đính kèm tối đa 3 ảnh. Hãy xóa bớt nếu muốn thay ảnh khác.") closeAfter:NO];
        return;
    }
    NSInteger remaining = (NSInteger)kSDVBugReportMaxMediaCount - (NSInteger)_mediaItems.count;
    UIAlertController *sheet = [UIAlertController alertControllerWithTitle:SDVL(@"Attach Photos", @"Thêm ảnh minh họa")
        message:SDVL(@"Pick from Photos Library or browse in the Files app.", @"Chọn từ Thư viện Ảnh hoặc từ ứng dụng Tệp.")
        preferredStyle:UIAlertControllerStyleActionSheet];
    [sheet addAction:[UIAlertAction actionWithTitle:SDVL(@"Photos Library", @"Thư viện ảnh") style:UIAlertActionStyleDefault handler:^(UIAlertAction *a) {
        (void)a;
        PHPickerConfiguration *cfg = [[PHPickerConfiguration alloc] init];
        cfg.selectionLimit = MAX(1, remaining);
        cfg.preferredAssetRepresentationMode = PHPickerConfigurationAssetRepresentationModeCompatible;
        cfg.filter = PHPickerFilter.imagesFilter;
        PHPickerViewController *pk = [[PHPickerViewController alloc] initWithConfiguration:cfg];
        pk.delegate = self;
        pk.modalPresentationStyle = UIModalPresentationFormSheet;
        [self presentViewController:pk animated:YES completion:nil];
    }]];
    [sheet addAction:[UIAlertAction actionWithTitle:SDVL(@"Choose from Files App", @"Chọn từ ứng dụng Tệp (Files)") style:UIAlertActionStyleDefault handler:^(UIAlertAction *a) {
        (void)a;
        NSArray<UTType *> *types = @[UTTypeImage];
        UIDocumentPickerViewController *dp = [[UIDocumentPickerViewController alloc] initForOpeningContentTypes:types asCopy:YES];
        dp.allowsMultipleSelection = NO;
        dp.delegate = self;
        dp.modalPresentationStyle = UIModalPresentationFormSheet;
        [self presentViewController:dp animated:YES completion:nil];
    }]];
    [sheet addAction:[UIAlertAction actionWithTitle:SDVL(@"Cancel", @"Hủy") style:UIAlertActionStyleCancel handler:nil]];
    if (sheet.popoverPresentationController) {
        sheet.popoverPresentationController.sourceView = sender ?: self.view;
        sheet.popoverPresentationController.sourceRect = sender ? sender.bounds : CGRectMake(self.view.bounds.size.width * 0.5, self.view.bounds.size.height * 0.5, 1, 1);
    }
    [self presentViewController:sheet animated:YES completion:nil];
}

-(void)appendPreparedMediaData:(NSData *)data name:(NSString *)name mime:(NSString *)mime thumb:(UIImage *)thumb {
    if (_mediaItems.count >= kSDVBugReportMaxMediaCount) {
        return;
    }
    if (!data.length) {
        [self showAlertTitle:SDVL(@"Unable to Read File", @"Không đọc được tệp") msg:SDVL(@"The photo is empty or unsupported.", @"Ảnh trống hoặc định dạng không hỗ trợ.") closeAfter:NO];
        return;
    }
    if (data.length > kSDVBugReportMaxSingleMediaBytes) {
        [self showAlertTitle:SDVL(@"File Too Large (> 7.5 MB)", @"Tệp quá lớn (> 7.5 MB)")
            msg:[NSString stringWithFormat:SDVL(@"'%@' is %@ (exceeds the 7.5 MB limit). Please select a smaller photo.", @"Ảnh '%@' nặng %@ (sau nén vẫn vượt 7.5 MB). Vui lòng chọn ảnh nhỏ hơn."), name, formatBytes(data.length)]
            closeAfter:NO];
        return;
    }
    unsigned long long zipSz = _attachSwitch.isOn ? [_bundle[@"bytes"] unsignedLongLongValue] : 0;
    if ([self totalMediaBytes] + data.length + zipSz > kSDVBugReportMaxTotalUploadBytes) {
        [self showAlertTitle:SDVL(@"Total Size Exceeds 8.5 MB", @"Tổng dung lượng vượt 8.5 MB")
            msg:SDVL(@"Combined photos + ErrorLogs.zip exceeds the upload limit. Remove a photo or disable the log attachment.", @"Tổng dung lượng ảnh + ErrorLogs.zip vượt giới hạn gửi. Hãy xóa bớt ảnh hoặc tắt đính kèm nhật ký.")
            closeAfter:NO];
        return;
    }
    [_mediaItems addObject:@{
        @"name": name ?: @"media.jpg",
        @"mime": mime ?: @"image/jpeg",
        @"data": data,
        @"thumb": thumb ?: NSNull.null
    }];
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleMedium] impactOccurred];
    [self rebuildMediaListUI];
}

-(void)picker:(PHPickerViewController *)picker didFinishPicking:(NSArray<PHPickerResult *> *)results {
    [picker dismissViewControllerAnimated:YES completion:^{
        if (!results.count) return;
        for (PHPickerResult *res in results) {
            NSItemProvider *prov = res.itemProvider;
            if (_mediaItems.count + (NSUInteger)_pendingMediaLoads >= kSDVBugReportMaxMediaCount) break;
            if (!prov) continue;
            if ([prov hasItemConformingToTypeIdentifier:UTTypeImage.identifier]) {
                [self beginMediaLoad];
                [prov loadDataRepresentationForTypeIdentifier:UTTypeImage.identifier completionHandler:^(NSData *rawData, NSError *err) {
                    if (!rawData.length || err) {
                        dispatch_async(dispatch_get_main_queue(), ^{
                            [self endMediaLoad];
                            [self showAlertTitle:SDVL(@"Unable to Read Image", @"Không đọc được ảnh") msg:err.localizedDescription ?: SDVL(@"Could not read the selected image.", @"Không thể đọc ảnh đã chọn.") closeAfter:NO];
                        });
                        return;
                    }
                    dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED, 0), ^{
                        UIImage *img = [UIImage imageWithData:rawData];
                        UIImage *scaled = img ? sdvResizeImageMaxSide(img, 1600.0) : nil;
                        NSData *jd = scaled ? UIImageJPEGRepresentation(scaled, 0.82) : nil;
                        UIImage *th = scaled ? sdvResizeImageMaxSide(scaled, 120.0) : nil;
                        dispatch_async(dispatch_get_main_queue(), ^{
                            self->_mediaSeq++;
                            NSString *fn = [NSString stringWithFormat:@"screenshot_%lu.jpg", (unsigned long)self->_mediaSeq];
                            [self endMediaLoad];
                            [self appendPreparedMediaData:jd name:fn mime:@"image/jpeg" thumb:th];
                        });
                    });
                }];
            }
        }
    }];
}

-(void)documentPicker:(UIDocumentPickerViewController *)controller didPickDocumentsAtURLs:(NSArray<NSURL *> *)urls {
    (void)controller;
    NSURL *u = urls.firstObject;
    if (!u || _sending || _mediaItems.count + (NSUInteger)_pendingMediaLoads >= kSDVBugReportMaxMediaCount) return;
    [self beginMediaLoad];
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED, 0), ^{
        BOOL shouldClean = ([u.path containsString:@"/tmp/"] || [u.path containsString:@"/Inbox/"]);
        // Guard against Jetsam OOM when picking huge RAW/uncompressed images from Files!
        BOOL scoped = [u startAccessingSecurityScopedResource];
        NSDictionary *fattrs = [fm() attributesOfItemAtPath:u.path error:nil];
        unsigned long long fileSz = [fattrs[NSFileSize] unsignedLongLongValue];
        if (fileSz == 0 || fileSz > 40ULL * 1024 * 1024) {
            if (scoped) [u stopAccessingSecurityScopedResource];
            if (shouldClean) [fm() removeItemAtURL:u error:nil];
            dispatch_async(dispatch_get_main_queue(), ^{
                [self endMediaLoad];
                [self showAlertTitle:SDVL(@"File Too Large", @"Tệp quá lớn") msg:SDVL(@"Image exceeds 40 MB or cannot be read. Please select a smaller JPG/PNG/HEIC file.", @"Ảnh đính kèm vượt quá 40 MB hoặc không đọc được. Vui lòng chọn ảnh nhẹ hơn (JPG/PNG/HEIC).") closeAfter:NO];
            });
            return;
        }
        NSData *raw = [NSData dataWithContentsOfURL:u options:NSDataReadingMappedIfSafe error:nil];
        if (scoped) [u stopAccessingSecurityScopedResource];
        UIImage *img = raw.length ? [UIImage imageWithData:raw] : nil;
        NSData *outData = nil;
        UIImage *thumb = nil;
        NSString *origStem = (u.lastPathComponent.length ? [u.lastPathComponent stringByDeletingPathExtension] : @"image");
        if (img) {
            UIImage *scaled = sdvResizeImageMaxSide(img, 1600.0);
            outData = UIImageJPEGRepresentation(scaled, 0.82);
            thumb = sdvResizeImageMaxSide(scaled, 120.0);
        }
        if (shouldClean) {
            [fm() removeItemAtURL:u error:nil];
        }
        dispatch_async(dispatch_get_main_queue(), ^{
            self->_mediaSeq++;
            NSString *fn = sdvSafeAsciiMultipartFilename([origStem stringByAppendingString:@".jpg"],
                [NSString stringWithFormat:@"image_%lu.jpg", (unsigned long)self->_mediaSeq]);
            [self endMediaLoad];
            [self appendPreparedMediaData:outData name:fn mime:@"image/jpeg" thumb:thumb];
        });
    });
}

-(void)textViewDidChange:(UITextView *)tv {
    NSString *txt = tv.text ?: @"";
    if (txt.length > 2000) {
        tv.text = sdvSafeTruncateUtf16(txt, 2000);
        txt = tv.text;
    }
    _descPlaceholder.hidden = (txt.length > 0);
    _charCountLbl.text = [NSString stringWithFormat:@"%lu / 2000", (unsigned long)txt.length];
}

-(BOOL)textFieldShouldReturn:(UITextField *)tf {
    [tf resignFirstResponder];
    return YES;
}

-(void)showAlertTitle:(NSString *)title msg:(NSString *)msg closeAfter:(BOOL)closeAfter {
    if (self.presentedViewController) return;
    UIAlertController *ac = [UIAlertController alertControllerWithTitle:title message:msg preferredStyle:UIAlertControllerStyleAlert];
    [ac addAction:[UIAlertAction actionWithTitle:SDVL(@"Close", @"Đóng") style:UIAlertActionStyleDefault handler:^(UIAlertAction *a) {
        (void)a;
        if (closeAfter) [self dismissSelf];
    }]];
    [self presentViewController:ac animated:YES completion:nil];
}

-(void)shareZipTapped:(UIButton *)sender {
    [self endEditingNow];
    if (!_bundle) _bundle = sdvBuildBugReportBundle(self.docsPath ?: @"");
    id urlObj = _bundle[@"url"];
    if (![urlObj isKindOfClass:NSURL.class]) {
        [self showAlertTitle:SDVL(@"No ErrorLogs.zip", @"Chưa có ErrorLogs.zip") msg:SDVL(@"Could not generate the error log archive.", @"Không tạo được tệp nén nhật ký lỗi.") closeAfter:NO];
        return;
    }
    UIActivityViewController *av = [[UIActivityViewController alloc] initWithActivityItems:@[urlObj] applicationActivities:nil];
    if (av.popoverPresentationController) {
        av.popoverPresentationController.sourceView = sender ?: self.view;
        av.popoverPresentationController.sourceRect = sender ? sender.bounds : CGRectMake(self.view.bounds.size.width * 0.5, self.view.bounds.size.height * 0.5, 1, 1);
    }
    [self presentViewController:av animated:YES completion:nil];
}

-(void)sendReportTapped {
    if (_sending) return;
    [self endEditingNow];

    NSString *desc = [(_descView.text ?: @"") stringByTrimmingCharactersInSet:NSCharacterSet.whitespaceAndNewlineCharacterSet];
    if (desc.length < 8) {
        [self showAlertTitle:SDVL(@"Description Too Short", @"Thiếu mô tả lỗi") msg:SDVL(@"Please describe what happened (at least 8 characters) so we can diagnose the issue.", @"Vui lòng ghi rõ vấn đề bạn gặp (ít nhất 8 ký tự) để admin kiểm tra chính xác.") closeAfter:NO];
        return;
    }

    if (!kSDVBugReportEndpoint.length) {
        UIAlertController *ac = [UIAlertController alertControllerWithTitle:SDVL(@"Bug Report Server Not Configured", @"Chưa gắn máy chủ Báo lỗi")
            message:SDVL(@"This build does not have a bug report relay endpoint configured. You can export ErrorLogs.zip and share it manually.", @"Bản build này chưa cấu hình đường link Cloudflare Worker nhận báo lỗi. Bạn có thể bấm Xuất ErrorLogs.zip để chia sẻ thủ công ngay bây giờ.")
            preferredStyle:UIAlertControllerStyleAlert];
        [ac addAction:[UIAlertAction actionWithTitle:SDVL(@"Export ErrorLogs.zip", @"Xuất ErrorLogs.zip") style:UIAlertActionStyleDefault handler:^(UIAlertAction *a) {
            (void)a;
            [self shareZipTapped:self->_shareBtn];
        }]];
        [ac addAction:[UIAlertAction actionWithTitle:SDVL(@"Later", @"Để sau") style:UIAlertActionStyleCancel handler:nil]];
        [self presentViewController:ac animated:YES completion:nil];
        return;
    }

    if (_pendingMediaLoads > 0) {
        [self showAlertTitle:SDVL(@"Processing Photos", @"Đang xử lý ảnh") msg:SDVL(@"Please wait a moment while attachments finish compressing, then tap Send again.", @"Vui lòng đợi vài giây để nén xong ảnh đính kèm rồi bấm Gửi lại.") closeAfter:NO];
        return;
    }

    if (_attachSwitch.isOn && !_bundle) {
        _bundle = sdvBuildBugReportBundle(self.docsPath ?: @"");
    }
    unsigned long long preZipSz = _attachSwitch.isOn ? [_bundle[@"bytes"] unsignedLongLongValue] : 0;
    if (_attachSwitch.isOn && preZipSz > kSDVBugReportMaxZipBytes) {
        [self showAlertTitle:SDVL(@"ErrorLogs.zip Too Large", @"Tệp ErrorLogs.zip vượt giới hạn")
            msg:SDVL(@"ErrorLogs.zip exceeds the server limit. Export ErrorLogs.zip to share manually or toggle off the log attachment.", @"Tệp nhật ký ErrorLogs.zip quá lớn so với giới hạn máy chủ nhận lỗi. Bạn có thể bấm Xuất ErrorLogs.zip để chia sẻ trực tiếp hoặc tắt công tắc đính kèm tệp log.")
            closeAfter:NO];
        return;
    }
    if ([self totalMediaBytes] + preZipSz > kSDVBugReportMaxTotalUploadBytes) {
        [self showAlertTitle:SDVL(@"Total Size Exceeds 8.5 MB", @"Tổng dung lượng vượt 8.5 MB")
            msg:SDVL(@"Combined attachments exceed the 8.5 MB upload limit. Remove a photo or disable ErrorLogs.zip.", @"Tổng dung lượng ảnh + ErrorLogs.zip vượt giới hạn gửi của Discord. Hãy xóa bớt tệp đính kèm hoặc tắt đính kèm tệp log.")
            closeAfter:NO];
        return;
    }

    double now = NSDate.date.timeIntervalSince1970;
    double last = [NSUserDefaults.standardUserDefaults doubleForKey:kSDVBugReportLastSentKey];
    if (last > 0 && (now - last) < kSDVBugReportCooldownSec) {
        NSInteger wait = (NSInteger)ceil(kSDVBugReportCooldownSec - (now - last));
        [self showAlertTitle:SDVL(@"Please Wait", @"Vui lòng đợi một chút") msg:[NSString stringWithFormat:SDVL(@"You recently sent a report. Please wait %ld seconds before sending another.", @"Bạn vừa gửi báo lỗi. Vui lòng đợi %ld giây nữa trước khi gửi tiếp."), (long)wait] closeAfter:NO];
        return;
    }

    _sending = YES;
    _sendBtn.enabled = NO;
    _sendBtn.alpha = 0.65;
    _addMediaBtn.enabled = NO;
    [_spinner startAnimating];

    NSString *cat = _categories[MAX(0, MIN((NSInteger)_categories.count - 1, _selectedCat))];
    NSString *contact = [(_contactField.text ?: @"") stringByTrimmingCharactersInSet:NSCharacterSet.whitespaceAndNewlineCharacterSet];
    BOOL attachZip = _attachSwitch.isOn;
    NSArray<NSDictionary *> *mediaCopy = [_mediaItems copy];
    NSString *docs = self.docsPath ?: @"";

    dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED, 0), ^{
        NSDictionary *b = self->_bundle ?: sdvBuildBugReportBundle(docs);
        NSData *zipData = nil;
        if (attachZip && [b[@"url"] isKindOfClass:NSURL.class]) {
            zipData = [NSData dataWithContentsOfURL:b[@"url"]];
            if (zipData.length > kSDVBugReportMaxZipBytes) zipData = nil;
        }
        NSDictionary<NSString *, NSString *> *fields = @{
            @"category":     cat,
            @"description":  desc,
            @"contact":      contact,
            @"appVersion":   b[@"appVersion"] ?: sdvEffectiveAppVersion(),
            @"iosVersion":   b[@"iosVersion"] ?: @"?",
            @"device":       b[@"device"] ?: @"iPhone",
            @"jitBuild":     b[@"jitBuild"] ?: @"0",
            @"jitActive":    b[@"jitActive"] ?: @"0",
            @"jitMode":      b[@"jitMode"] ?: @"0",
            @"enabledModCount": b[@"enabledModCount"] ?: @"0",
            @"ramInfo":      b[@"ramInfo"] ?: @"?",
            @"controlMode":  b[@"controlMode"] ?: @"?",
            @"modCount":     b[@"modCount"] ?: @"0",
            @"modsSummary":  b[@"modsSummary"] ?: @"",
            @"issueSummary": b[@"issueSummary"] ?: @"",
            @"deviceHash":   b[@"deviceHash"] ?: @"anon"
        };

        NSString *boundary = [NSString stringWithFormat:@"----GardenReport%@", NSUUID.UUID.UUIDString];
        NSData *body = sdvBuildMultipartBody(fields, zipData, @"ErrorLogs.zip", mediaCopy, boundary);

        NSURL *epUrl = [NSURL URLWithString:kSDVBugReportEndpoint];
        NSMutableURLRequest *req = [NSMutableURLRequest requestWithURL:epUrl cachePolicy:NSURLRequestReloadIgnoringLocalCacheData timeoutInterval:45.0];
        req.HTTPMethod = @"POST";
        [req setValue:[NSString stringWithFormat:@"multipart/form-data; boundary=%@", boundary] forHTTPHeaderField:@"Content-Type"];
        [req setValue:@"GardenLauncher-iOS" forHTTPHeaderField:@"X-Garden-App"];
        [req setValue:kSDVBugReportClientKey forHTTPHeaderField:@"X-Garden-Key"];
        [req setValue:[NSString stringWithFormat:@"GardenLauncher-iOS/%@", sdvEffectiveAppVersion()] forHTTPHeaderField:@"User-Agent"];
        req.HTTPBody = body;

        NSURLSessionDataTask *task = [NSURLSession.sharedSession dataTaskWithRequest:req completionHandler:^(NSData *data, NSURLResponse *resp, NSError *err) {
            NSInteger code = [resp isKindOfClass:NSHTTPURLResponse.class] ? ((NSHTTPURLResponse *)resp).statusCode : 0;
            NSDictionary *j = data.length ? [NSJSONSerialization JSONObjectWithData:data options:0 error:nil] : nil;
            dispatch_async(dispatch_get_main_queue(), ^{
                self->_sending = NO;
                self->_sendBtn.enabled = YES;
                self->_sendBtn.alpha = 1.0;
                self->_addMediaBtn.enabled = (self->_mediaItems.count < kSDVBugReportMaxMediaCount);
                [self->_spinner stopAnimating];

                if (!err && code >= 200 && code < 300 && [j isKindOfClass:NSDictionary.class] && [j[@"ok"] boolValue]) {
                    [NSUserDefaults.standardUserDefaults setDouble:NSDate.date.timeIntervalSince1970 forKey:kSDVBugReportLastSentKey];
                    [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeSuccess];
                    NSString *rid = [j[@"reportId"] isKindOfClass:NSString.class] ? j[@"reportId"] : @"OK";
                    [self showAlertTitle:SDVL(@"Bug Report Sent!", @"Đã gửi báo lỗi thành công!")
                                     msg:[NSString stringWithFormat:SDVL(@"Report ID: #%@\n\nThank you for sending your diagnostics and feedback!", @"Mã báo lỗi: #%@\n\nCảm ơn bạn đã gửi phản hồi kèm nhật ký lỗi & ảnh cho Admin!"), rid]
                              closeAfter:YES];
                } else {
                    [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeError];
                    NSString *reason = ([j isKindOfClass:NSDictionary.class] && [j[@"error"] isKindOfClass:NSString.class])
                        ? j[@"error"]
                        : (err.localizedDescription ?: [NSString stringWithFormat:SDVL(@"Server returned HTTP %ld.", @"Máy chủ trả về mã lỗi HTTP %ld."), (long)code]);
                    UIAlertController *ac = [UIAlertController alertControllerWithTitle:SDVL(@"Failed to Send Report", @"Gửi báo lỗi chưa thành công")
                        message:[NSString stringWithFormat:SDVL(@"%@\n\nPlease try again or export ErrorLogs.zip to share manually.", @"%@\n\nBạn có thể thử lại hoặc bấm Xuất ErrorLogs.zip để gửi thủ công."), reason]
                        preferredStyle:UIAlertControllerStyleAlert];
                    [ac addAction:[UIAlertAction actionWithTitle:SDVL(@"Export ErrorLogs.zip", @"Xuất ErrorLogs.zip") style:UIAlertActionStyleDefault handler:^(UIAlertAction *a) {
                        (void)a;
                        [self shareZipTapped:self->_shareBtn];
                    }]];
                    [ac addAction:[UIAlertAction actionWithTitle:SDVL(@"Close", @"Đóng") style:UIAlertActionStyleCancel handler:nil]];
                    [self presentViewController:ac animated:YES completion:nil];
                }
            });
        }];
        [task resume];
    });
}
@end
