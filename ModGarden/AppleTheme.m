#import <UIKit/UIKit.h>
#import <QuartzCore/QuartzCore.h>

// ============================================================================
// NATIVE APPLE iOS DESIGN SYSTEM (Settings / Files / Control Center Aesthetic)
// 100% UIKit Dynamic System Colors · SF Pro · Animated SF Symbols · Popovers
// Designed for iOS / iPadOS 14.0 through 27+ (Light & Dark Mode adaptive)
// ============================================================================

static inline UIColor *rgb(uint32_t hex) {
    return [UIColor colorWithRed:((hex >> 16) & 0xFF) / 255.0
                           green:((hex >> 8) & 0xFF) / 255.0
                            blue:(hex & 0xFF) / 255.0
                           alpha:1.0];
}

static inline UIColor *rgba(uint32_t hex, CGFloat a) {
    return [UIColor colorWithRed:((hex >> 16) & 0xFF) / 255.0
                           green:((hex >> 8) & 0xFF) / 255.0
                            blue:(hex & 0xFF) / 255.0
                           alpha:a];
}

// Dynamic Apple System Color Tokens
#define kBgCanvas          UIColor.systemGroupedBackgroundColor
#define kBgSidebar         UIColor.secondarySystemGroupedBackgroundColor
#define kBgCard            UIColor.secondarySystemGroupedBackgroundColor
#define kBgCardSubtle      UIColor.tertiarySystemFillColor
#define kBgCardDim         UIColor.tertiarySystemGroupedBackgroundColor
#define kSepColor          UIColor.separatorColor
#define kInkPrimary        UIColor.labelColor
#define kInkSecondary      UIColor.secondaryLabelColor
#define kInkTertiary       UIColor.tertiaryLabelColor

#define kTintBlue          UIColor.systemBlueColor
#define kTintGreen         UIColor.systemGreenColor
#define kTintOrange        UIColor.systemOrangeColor
#define kTintRed           UIColor.systemRedColor
#define kTintIndigo        UIColor.systemIndigoColor
#define kTintPurple        UIColor.systemPurpleColor
#define kTintTeal          UIColor.systemTealColor
#define kTintPink          UIColor.systemPinkColor

static inline UIFont *iosFont(CGFloat pt, UIFontWeight w) {
    return [UIFont systemFontOfSize:pt weight:w];
}

static inline UIFont *iosMonoDigits(CGFloat pt, UIFontWeight w) {
    return [UIFont monospacedDigitSystemFontOfSize:pt weight:w];
}

static inline UIImage *sfIcon(NSString *name, CGFloat pt, UIImageSymbolWeight w) {
    if (!name.length) return nil;
    UIImageSymbolConfiguration *cfg = [UIImageSymbolConfiguration configurationWithPointSize:pt weight:w];
    UIImage *img = [UIImage systemImageNamed:name withConfiguration:cfg];
    if (!img) {
        // Guaranteed iOS 13/14 SF Symbols fallbacks for newer iOS 15–17 symbol names
        static NSDictionary<NSString *, NSString *> *sFallbackMap = nil;
        static dispatch_once_t once;
        dispatch_once(&once, ^{
            sFallbackMap = @{
                @"iphone.gen3": @"iphone",
                @"hand.raised.fingers.spread.fill": @"hand.raised.fill",
                @"bolt.badge.checkmark.fill": @"bolt.circle.fill",
                @"bolt.shield.fill": @"shield.fill",
                @"shield.lefthalf.filled": @"shield.lefthalf.fill",
                @"circle.lefthalf.filled": @"circle.lefthalf.fill",
                @"rectangle.lefthalf.inset.filled": @"rectangle.lefthalf.fill",
                @"rectangle.topthird.inset.filled": @"rectangle.topthird.inset",
                @"memorychip.fill": @"memorychip",
                @"battery.75": @"battery.100",
                @"repeat.circle.fill": @"repeat",
                @"arrow.down.to.line.compact": @"arrow.down.to.line",
                @"gauge.medium": @"gauge",
                @"hand.tap.fill": @"hand.point.up.left.fill",
                @"rectangle.resize": @"arrow.up.left.and.arrow.down.right",
                @"folder.fill.badge.gearshape": @"folder.fill",
                @"cup.and.saucer.fill": @"heart.circle.fill",
                @"qrcode.viewfinder": @"qrcode",
                @"paintpalette.fill": @"paintbrush.fill",
                @"swatchpalette.fill": @"paintbrush.fill",
                @"photo.badge.arrow.down": @"square.and.arrow.down",
                @"puzzlepiece.extension.fill": @"puzzlepiece.fill",
                @"speaker.wave.2.fill": @"speaker.2.fill",
                @"doc.zipper": @"doc.fill",
                @"checkerboard.rectangle": @"square.grid.2x2.fill",
                @"dot.radiowaves.left.and.right": @"antenna.radiowaves.left.and.right",
                @"heart.text.square.fill": @"heart.fill",
                @"gift.fill": @"heart.circle.fill",
                @"arrow.up.left.and.down.right.and.arrow.up.right.and.down.left": @"arrow.up.left.and.arrow.down.right",
                @"slider.horizontal.below.rectangle": @"slider.horizontal.3"
            };
        });
        NSString *fb = sFallbackMap[name];
        if (fb.length) {
            img = [UIImage systemImageNamed:fb withConfiguration:cfg];
        }
    }
    return img ? [img imageWithRenderingMode:UIImageRenderingModeAlwaysTemplate] : nil;
}

static UIStackView *mkVStack(CGFloat spacing) {
    UIStackView *s = [UIStackView new];
    s.axis = UILayoutConstraintAxisVertical;
    s.spacing = spacing;
    s.alignment = UIStackViewAlignmentFill;
    return s;
}

static UIStackView *mkHStack(CGFloat spacing) {
    UIStackView *s = [UIStackView new];
    s.axis = UILayoutConstraintAxisHorizontal;
    s.spacing = spacing;
    s.alignment = UIStackViewAlignmentCenter;
    return s;
}

static void pinAll(UIView *child, UIView *parent, CGFloat inset) {
    child.translatesAutoresizingMaskIntoConstraints = NO;
    [NSLayoutConstraint activateConstraints:@[
        [child.leadingAnchor constraintEqualToAnchor:parent.leadingAnchor constant:inset],
        [child.trailingAnchor constraintEqualToAnchor:parent.trailingAnchor constant:-inset],
        [child.topAnchor constraintEqualToAnchor:parent.topAnchor constant:inset],
        [child.bottomAnchor constraintEqualToAnchor:parent.bottomAnchor constant:-inset]
    ]];
}

static void pinInsets(UIView *child, UIView *parent, UIEdgeInsets e) {
    child.translatesAutoresizingMaskIntoConstraints = NO;
    [NSLayoutConstraint activateConstraints:@[
        [child.leadingAnchor constraintEqualToAnchor:parent.leadingAnchor constant:e.left],
        [child.trailingAnchor constraintEqualToAnchor:parent.trailingAnchor constant:-e.right],
        [child.topAnchor constraintEqualToAnchor:parent.topAnchor constant:e.top],
        [child.bottomAnchor constraintEqualToAnchor:parent.bottomAnchor constant:-e.bottom]
    ]];
}

static UILabel *mkLabel(NSString *text, CGFloat size, UIFontWeight weight, UIColor *color) {
    UILabel *l = [UILabel new];
    l.text = text;
    l.font = iosFont(size, weight);
    l.textColor = color;
    l.numberOfLines = 0;
    return l;
}

static UILabel *mkSectionHeader(NSString *title) {
    UILabel *l = [UILabel new];
    l.text = [title uppercaseString];
    l.font = iosFont(11.5, UIFontWeightSemibold);
    l.textColor = kInkSecondary;
    l.numberOfLines = 1;
    UIView *wrap = nil;
    (void)wrap;
    return l;
}

static UIView *mkSectionTitle(NSString *title) {
    UIView *box = [UIView new];
    UILabel *l = mkSectionHeader(title);
    [box addSubview:l];
    pinInsets(l, box, UIEdgeInsetsMake(6, 12, 0, 12));
    return box;
}

static UIView *mkHairline(void) {
    UIView *v = [UIView new];
    v.backgroundColor = kSepColor;
    v.translatesAutoresizingMaskIntoConstraints = NO;
    [v.heightAnchor constraintEqualToConstant:0.5].active = YES;
    return v;
}

static UIView *mkInsetHairline(CGFloat leftInset) {
    UIView *wrap = [UIView new];
    UIView *line = [UIView new];
    line.backgroundColor = kSepColor;
    line.translatesAutoresizingMaskIntoConstraints = NO;
    [wrap addSubview:line];
    [NSLayoutConstraint activateConstraints:@[
        [line.leadingAnchor constraintEqualToAnchor:wrap.leadingAnchor constant:leftInset],
        [line.trailingAnchor constraintEqualToAnchor:wrap.trailingAnchor],
        [line.topAnchor constraintEqualToAnchor:wrap.topAnchor],
        [line.bottomAnchor constraintEqualToAnchor:wrap.bottomAnchor],
        [line.heightAnchor constraintEqualToConstant:0.5]
    ]];
    return wrap;
}

// ============================================================================
// CLEAN STATIC FEATURE ICON BADGES (Native Apple Settings Rounded-Square Style)
// ============================================================================
typedef NS_ENUM(NSInteger, SDVIconAnimStyle) {
    SDVIconAnimNone    = 0,
    SDVIconAnimPulse   = 1,
    SDVIconAnimBreathe = 2,
    SDVIconAnimWiggle  = 3,
    SDVIconAnimSparkle = 4,
    SDVIconAnimSweep   = 5
};

static SDVIconAnimStyle sdvInferIconAnimStyle(NSString *symbolName) {
    (void)symbolName;
    return SDVIconAnimNone;
}

@interface SDVAnimatedIconBadge : UIView
@property(nonatomic, assign) SDVIconAnimStyle animStyle;
-(instancetype)initWithSymbol:(NSString *)symbolName color:(UIColor *)bgColor size:(CGFloat)boxSize anim:(SDVIconAnimStyle)anim;
-(void)playTapBounce;
@end

@implementation SDVAnimatedIconBadge {
    UIImageView *_iconView;
    UIColor *_baseColor;
    CGFloat _boxSize;
}

-(instancetype)initWithSymbol:(NSString *)symbolName color:(UIColor *)bgColor size:(CGFloat)boxSize anim:(SDVIconAnimStyle)anim {
    self = [super initWithFrame:CGRectZero];
    if (self) {
        _baseColor = bgColor ?: kTintBlue;
        _boxSize = boxSize;
        _animStyle = anim;
        self.backgroundColor = _baseColor;
        self.layer.cornerRadius = round(boxSize * 0.26);
        self.layer.cornerCurve = kCACornerCurveContinuous;
        self.clipsToBounds = YES;
        self.translatesAutoresizingMaskIntoConstraints = NO;
        [self.widthAnchor constraintEqualToConstant:boxSize].active = YES;
        [self.heightAnchor constraintEqualToConstant:boxSize].active = YES;
        [self setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
        [self setContentCompressionResistancePriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];

        _iconView = [[UIImageView alloc] initWithImage:sfIcon(symbolName, boxSize * 0.54, UIImageSymbolWeightSemibold)];
        _iconView.tintColor = UIColor.whiteColor;
        _iconView.contentMode = UIViewContentModeScaleAspectFit;
        _iconView.translatesAutoresizingMaskIntoConstraints = NO;
        [self addSubview:_iconView];
        [NSLayoutConstraint activateConstraints:@[
            [_iconView.centerXAnchor constraintEqualToAnchor:self.centerXAnchor],
            [_iconView.centerYAnchor constraintEqualToAnchor:self.centerYAnchor]
        ]];
    }
    return self;
}

-(void)playTapBounce {
    // Clean static icon badges (no ambient or tap animations)
}
@end

static SDVAnimatedIconBadge *mkAnimatedIconBadge(NSString *symbolName, UIColor *bgColor, CGFloat boxSize, SDVIconAnimStyle anim) {
    return [[SDVAnimatedIconBadge alloc] initWithSymbol:symbolName color:bgColor size:boxSize anim:anim];
}

// Clean Apple Settings rounded-square colored SF Symbol badge
static UIView *mkSettingsIconBadge(NSString *symbolName, UIColor *bgColor, CGFloat boxSize) {
    return mkAnimatedIconBadge(symbolName, bgColor, boxSize, SDVIconAnimNone);
}

// Clean Native Apple Inset Grouped Card Surface & Hairline
static UIView *mkGroupedCard(UIView *inner, UIEdgeInsets pad) {
    UIView *card = [UIView new];
    card.backgroundColor = kBgCard;
    card.layer.cornerRadius = 12.0;
    card.layer.cornerCurve = kCACornerCurveContinuous;
    card.layer.borderWidth = 0.5;
    card.layer.borderColor = kSepColor.CGColor;
    card.clipsToBounds = YES;
    [card addSubview:inner];
    pinInsets(inner, card, pad);
    return card;
}

// Native Apple Inset Grouped List (joins multiple row views with 0.5pt hairline separators!)
static UIView *mkGroupedRows(NSArray<UIView *> *rows, CGFloat sepLeftInset) {
    UIStackView *st = mkVStack(0);
    for (NSUInteger i = 0; i < rows.count; i++) {
        UIView *rWrap = [UIView new];
        [rWrap addSubview:rows[i]];
        pinInsets(rows[i], rWrap, UIEdgeInsetsMake(10, 14, 10, 14));
        [st addArrangedSubview:rWrap];
        if (i + 1 < rows.count) {
            [st addArrangedSubview:mkInsetHairline(sepLeftInset)];
        }
    }
    return mkGroupedCard(st, UIEdgeInsetsZero);
}

// Native Apple Tinted Pill Tag
static UILabel *mkBadgePill(NSString *text, UIColor *bg, UIColor *fg, CGFloat size) {
    UILabel *l = [UILabel new];
    l.text = [NSString stringWithFormat:@"  %@  ", text];
    l.font = iosFont(size, UIFontWeightSemibold);
    l.textColor = fg;
    l.backgroundColor = bg;
    l.layer.cornerRadius = 7.0;
    l.layer.cornerCurve = kCACornerCurveContinuous;
    l.clipsToBounds = YES;
    l.translatesAutoresizingMaskIntoConstraints = NO;
    [l setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
    [l setContentCompressionResistancePriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
    [l.heightAnchor constraintGreaterThanOrEqualToConstant:size + 9.0].active = YES;
    return l;
}

// Native Apple Interactive Button with smooth tactile spring-opacity press feedback (iOS 14–26+)
@interface SDVAppleButton : UIButton
@property(nonatomic, strong) UIColor *normalBg;
@property(nonatomic, assign) CGFloat cornerRad;
@end

@implementation SDVAppleButton
-(instancetype)initWithFrame:(CGRect)frame {
    self = [super initWithFrame:frame];
    if (self) {
        self.layer.cornerCurve = kCACornerCurveContinuous;
        self.clipsToBounds = YES;
    }
    return self;
}
-(void)setHighlighted:(BOOL)highlighted {
    [super setHighlighted:highlighted];
    [UIView animateWithDuration:0.12 delay:0 options:UIViewAnimationOptionAllowUserInteraction | UIViewAnimationOptionBeginFromCurrentState animations:^{
        self.alpha = highlighted ? 0.65 : 1.0;
        self.transform = highlighted ? CGAffineTransformMakeScale(0.985, 0.985) : CGAffineTransformIdentity;
    } completion:nil];
}
@end

static SDVAppleButton *mkIOSButton(NSString *title, NSString *sfSymbol, UIColor *bg, UIColor *fg, CGFloat fontSize, UIEdgeInsets pad) {
    SDVAppleButton *b = [SDVAppleButton buttonWithType:UIButtonTypeCustom];
    b.normalBg = bg;
    b.backgroundColor = bg;
    b.layer.cornerRadius = 11.0;
    b.layer.cornerCurve = kCACornerCurveContinuous;
    b.tintColor = fg;
    [b setTitleColor:fg forState:UIControlStateNormal];
    b.titleLabel.font = iosFont(fontSize, UIFontWeightSemibold);
    b.titleLabel.lineBreakMode = NSLineBreakByTruncatingTail;
#pragma clang diagnostic push
#pragma clang diagnostic ignored "-Wdeprecated-declarations"
    b.contentEdgeInsets = pad;
    if (title.length) [b setTitle:title forState:UIControlStateNormal];
    if (sfSymbol.length) {
        UIImage *img = sfIcon(sfSymbol, fontSize, UIImageSymbolWeightSemibold);
        if (img) {
            [b setImage:img forState:UIControlStateNormal];
            if (title.length) {
                b.imageEdgeInsets = UIEdgeInsetsMake(0, -3, 0, 3);
                b.titleEdgeInsets = UIEdgeInsetsMake(0, 3, 0, -3);
            }
        }
    }
#pragma clang diagnostic pop
    return b;
}

// Native Apple Frosted Glass Container (adapts seamlessly to iOS 14–18 Blur & iOS 26 Liquid Glass!)
static UIVisualEffectView *mkGlassCard(UIBlurEffectStyle style, CGFloat radius) {
    UIVisualEffectView *blur = [[UIVisualEffectView alloc] initWithEffect:[UIBlurEffect effectWithStyle:style]];
    blur.layer.cornerRadius = radius;
    blur.layer.cornerCurve = kCACornerCurveContinuous;
    blur.clipsToBounds = YES;
    blur.layer.borderWidth = 0.5;
    blur.layer.borderColor = [UIColor colorWithWhite:1.0 alpha:0.20].CGColor;
    return blur;
}

// Clean static surface helpers (aurora ambient animations removed for clean, crisp everyday UI)
static inline void sdvSetAuroraBackdropEnabled(BOOL enabled) { (void)enabled; }

// ============================================================================
// FEATURE INFO POPOVER (Inline ⓘ button -> Native Floating Apple Popover)
// Replaces verbose small notes with crisp on-demand EN/VI explanations!
// ============================================================================
static UIViewController *sdvNearestViewController(UIView *v) {
    UIResponder *r = v.nextResponder;
    while (r) {
        if ([r isKindOfClass:UIViewController.class]) return (UIViewController *)r;
        r = r.nextResponder;
    }
    return nil;
}

@interface SDVFeatureInfoPopoverController : UIViewController <UIPopoverPresentationControllerDelegate>
@property(nonatomic, copy) NSString *infoTitle;
@property(nonatomic, copy) NSString *infoBody;
@property(nonatomic, copy) NSString *infoSymbol;
@property(nonatomic, strong) UIColor *infoColor;
@property(nonatomic, assign) SDVIconAnimStyle infoAnim;
@end

@implementation SDVFeatureInfoPopoverController
-(void)viewDidLoad {
    [super viewDidLoad];
    self.view.backgroundColor = UIColor.clearColor;

    UIVisualEffectView *blur = [[UIVisualEffectView alloc] initWithEffect:[UIBlurEffect effectWithStyle:UIBlurEffectStyleSystemMaterial]];
    [self.view addSubview:blur];
    pinAll(blur, self.view, 0);

    UIStackView *root = mkVStack(10);
    UIStackView *hdr = mkHStack(10);
    SDVAnimatedIconBadge *badge = mkAnimatedIconBadge(_infoSymbol ?: @"info.circle.fill", _infoColor ?: kTintBlue, 34, _infoAnim);
    UILabel *tLbl = mkLabel(_infoTitle ?: @"", 15, UIFontWeightSemibold, kInkPrimary);
    tLbl.numberOfLines = 2;
    [hdr addArrangedSubview:badge];
    [hdr addArrangedSubview:tLbl];
    [root addArrangedSubview:hdr];

    UILabel *bLbl = mkLabel(_infoBody ?: @"", 13, UIFontWeightRegular, kInkSecondary);
    bLbl.numberOfLines = 0;
    [root addArrangedSubview:bLbl];

    [blur.contentView addSubview:root];
    pinInsets(root, blur.contentView, UIEdgeInsetsMake(14, 15, 14, 15));

    CGFloat popW = 304.0;
    CGSize fit = [root systemLayoutSizeFittingSize:CGSizeMake(popW - 30.0, UILayoutFittingCompressedSize.height)
                     withHorizontalFittingPriority:UILayoutPriorityRequired
                           verticalFittingPriority:UILayoutPriorityFittingSizeLevel];
    self.preferredContentSize = CGSizeMake(popW, MIN(270.0, MAX(86.0, ceil(fit.height) + 28.0)));
}

-(UIModalPresentationStyle)adaptivePresentationStyleForPresentationController:(UIPresentationController *)controller {
    return UIModalPresentationNone;
}

-(UIModalPresentationStyle)adaptivePresentationStyleForPresentationController:(UIPresentationController *)controller traitCollection:(UITraitCollection *)traitCollection {
    return UIModalPresentationNone;
}
@end

@interface SDVFeatureInfoButton : UIButton
@property(nonatomic, copy) NSString *infoTitle;
@property(nonatomic, copy) NSString *infoBody;
@property(nonatomic, copy) NSString *infoSymbol;
@property(nonatomic, strong) UIColor *infoColor;
@property(nonatomic, assign) SDVIconAnimStyle infoAnim;
@end

@implementation SDVFeatureInfoButton
-(instancetype)initWithFrame:(CGRect)frame {
    self = [super initWithFrame:frame];
    if (self) {
        self.tintColor = kInkTertiary;
        [self setImage:sfIcon(@"info.circle", 15.5, UIImageSymbolWeightMedium) forState:UIControlStateNormal];
        self.translatesAutoresizingMaskIntoConstraints = NO;
        [self.widthAnchor constraintEqualToConstant:28.0].active = YES;
        [self.heightAnchor constraintEqualToConstant:28.0].active = YES;
        [self setContentHuggingPriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
        [self setContentCompressionResistancePriority:UILayoutPriorityRequired forAxis:UILayoutConstraintAxisHorizontal];
        [self addTarget:self action:@selector(showInfoTapped) forControlEvents:UIControlEventTouchUpInside];
    }
    return self;
}

-(void)setHighlighted:(BOOL)highlighted {
    [super setHighlighted:highlighted];
    self.tintColor = highlighted ? kTintBlue : kInkTertiary;
    self.transform = highlighted ? CGAffineTransformMakeScale(0.90, 0.90) : CGAffineTransformIdentity;
}

-(void)showInfoTapped {
    if (!_infoBody.length) return;
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    UIViewController *host = sdvNearestViewController(self);
    if (!host || host.presentedViewController) return;
    SDVFeatureInfoPopoverController *pop = [SDVFeatureInfoPopoverController new];
    pop.infoTitle = _infoTitle;
    pop.infoBody = _infoBody;
    pop.infoSymbol = _infoSymbol;
    pop.infoColor = _infoColor;
    pop.infoAnim = _infoAnim;
    pop.modalPresentationStyle = UIModalPresentationPopover;
    UIPopoverPresentationController *ppc = pop.popoverPresentationController;
    ppc.delegate = pop;
    ppc.sourceView = self;
    ppc.sourceRect = self.bounds;
    ppc.permittedArrowDirections = UIPopoverArrowDirectionAny;
    [host presentViewController:pop animated:YES completion:nil];
}
@end

static SDVFeatureInfoButton *mkFeatureInfoButton(NSString *title, NSString *body, NSString *symbol, UIColor *color) {
    SDVFeatureInfoButton *b = [SDVFeatureInfoButton buttonWithType:UIButtonTypeCustom];
    b.infoTitle = title;
    b.infoBody = body;
    b.infoSymbol = symbol;
    b.infoColor = color;
    b.infoAnim = sdvInferIconAnimStyle(symbol);
    return b;
}

// ============================================================================
// FIRST-LAUNCH LANGUAGE PICKER SHEET (English Default · Tiếng Việt Optional)
// ============================================================================
@interface SDVLanguageWelcomeViewController : UIViewController
@property(nonatomic, copy) void (^onComplete)(NSString *selectedLang);
@end

@implementation SDVLanguageWelcomeViewController {
    NSString *_selectedLang;
    UIButton *_enCard;
    UIButton *_viCard;
    UIImageView *_enCheck;
    UIImageView *_viCheck;
    SDVAppleButton *_continueBtn;
    UILabel *_subLbl;
    UIView *_modalCard;
}

-(void)viewDidLoad {
    [super viewDidLoad];
    _selectedLang = sdvCurrentLangCode();
    self.view.backgroundColor = [UIColor colorWithWhite:0.0 alpha:0.35];

    UIVisualEffectView *bgBlur = [[UIVisualEffectView alloc] initWithEffect:[UIBlurEffect effectWithStyle:UIBlurEffectStyleSystemMaterial]];
    [self.view addSubview:bgBlur];
    pinAll(bgBlur, self.view, 0);

    _modalCard = [UIView new];
    _modalCard.backgroundColor = kBgCard;
    _modalCard.layer.cornerRadius = 18.0;
    _modalCard.layer.cornerCurve = kCACornerCurveContinuous;
    _modalCard.layer.borderWidth = 0.5;
    _modalCard.layer.borderColor = kSepColor.CGColor;
    _modalCard.layer.shadowColor = UIColor.blackColor.CGColor;
    _modalCard.layer.shadowOpacity = 0.24;
    _modalCard.layer.shadowRadius = 24.0;
    _modalCard.layer.shadowOffset = CGSizeMake(0, 10);
    _modalCard.translatesAutoresizingMaskIntoConstraints = NO;
    [self.view addSubview:_modalCard];

    NSLayoutConstraint *maxW = [_modalCard.widthAnchor constraintEqualToConstant:430.0];
    maxW.priority = UILayoutPriorityDefaultHigh;
    [NSLayoutConstraint activateConstraints:@[
        [_modalCard.centerXAnchor constraintEqualToAnchor:self.view.safeAreaLayoutGuide.centerXAnchor],
        [_modalCard.centerYAnchor constraintEqualToAnchor:self.view.safeAreaLayoutGuide.centerYAnchor],
        maxW,
        [_modalCard.widthAnchor constraintLessThanOrEqualToAnchor:self.view.safeAreaLayoutGuide.widthAnchor constant:-28.0]
    ]];

    UIStackView *st = mkVStack(14);
    st.alignment = UIStackViewAlignmentFill;

    // Header: Slime Icon + Title + Subtitle
    UIStackView *hdr = mkHStack(12);
    UIImage *appIcon = [UIImage imageNamed:@"AppIcon60x60"] ?: [UIImage imageNamed:@"orchard.png"];
    UIImageView *iv = [[UIImageView alloc] initWithImage:appIcon];
    iv.contentMode = UIViewContentModeScaleAspectFill;
    iv.layer.cornerRadius = 12.0;
    iv.layer.cornerCurve = kCACornerCurveContinuous;
    iv.clipsToBounds = YES;
    iv.translatesAutoresizingMaskIntoConstraints = NO;
    [iv.widthAnchor constraintEqualToConstant:48.0].active = YES;
    [iv.heightAnchor constraintEqualToConstant:48.0].active = YES;

    UIStackView *hdrTxt = mkVStack(2);
    UILabel *titleLbl = mkLabel(@"Garden Launcher", 20, UIFontWeightBold, kInkPrimary);
    _subLbl = mkLabel(@"Choose your language · Chọn ngôn ngữ", 13, UIFontWeightRegular, kInkSecondary);
    [hdrTxt addArrangedSubview:titleLbl];
    [hdrTxt addArrangedSubview:_subLbl];
    [hdr addArrangedSubview:iv];
    [hdr addArrangedSubview:hdrTxt];
    [st addArrangedSubview:hdr];

    // Two side-by-side selectable language cards
    UIStackView *cardsRow = mkHStack(10);
    cardsRow.distribution = UIStackViewDistributionFillEqually;
    cardsRow.alignment = UIStackViewAlignmentFill;

    _enCard = [self buildLangOptionCard:@"EN" title:@"English" subtitle:@"Default · Global" tint:kTintBlue tag:0 checkOut:&_enCheck];
    _viCard = [self buildLangOptionCard:@"VI" title:@"Tiếng Việt" subtitle:@"Vietnamese" tint:kTintRed tag:1 checkOut:&_viCheck];
    [cardsRow addArrangedSubview:_enCard];
    [cardsRow addArrangedSubview:_viCard];
    [st addArrangedSubview:cardsRow];

    _continueBtn = mkIOSButton(@"Continue", @"arrow.right.circle.fill", kTintBlue, UIColor.whiteColor, 15, UIEdgeInsetsMake(12, 16, 12, 16));
    [_continueBtn.heightAnchor constraintEqualToConstant:44.0].active = YES;
    [_continueBtn addTarget:self action:@selector(continueTapped) forControlEvents:UIControlEventTouchUpInside];
    [st addArrangedSubview:_continueBtn];

    [_modalCard addSubview:st];
    pinInsets(st, _modalCard, UIEdgeInsetsMake(20, 20, 20, 20));

    [self refreshSelectionVisuals];
}

-(UIButton *)buildLangOptionCard:(NSString *)code title:(NSString *)title subtitle:(NSString *)sub tint:(UIColor *)tint tag:(NSInteger)tag checkOut:(UIImageView * __strong *)checkOut {
    UIButton *card = [UIButton buttonWithType:UIButtonTypeCustom];
    card.tag = tag;
    card.backgroundColor = kBgCardSubtle;
    card.layer.cornerRadius = 14.0;
    card.layer.cornerCurve = kCACornerCurveContinuous;
    card.layer.borderWidth = 1.5;
    card.layer.borderColor = UIColor.clearColor.CGColor;
    [card addTarget:self action:@selector(langOptionTapped:) forControlEvents:UIControlEventTouchUpInside];

    UIStackView *inner = mkVStack(6);
    inner.userInteractionEnabled = NO;

    UIStackView *top = mkHStack(6);
    UILabel *codeBadge = mkBadgePill(code, [tint colorWithAlphaComponent:0.18], tint, 11.5);
    UIImageView *chk = [[UIImageView alloc] initWithImage:sfIcon(@"checkmark.circle.fill", 18, UIImageSymbolWeightSemibold)];
    chk.tintColor = tint;
    chk.translatesAutoresizingMaskIntoConstraints = NO;
    [top addArrangedSubview:codeBadge];
    [top addArrangedSubview:[UIView new]];
    [top addArrangedSubview:chk];
    [inner addArrangedSubview:top];

    [inner addArrangedSubview:mkLabel(title, 15.5, UIFontWeightSemibold, kInkPrimary)];
    [inner addArrangedSubview:mkLabel(sub, 12, UIFontWeightRegular, kInkSecondary)];

    [card addSubview:inner];
    pinInsets(inner, card, UIEdgeInsetsMake(12, 12, 12, 12));
    if (checkOut) *checkOut = chk;
    return card;
}

-(void)langOptionTapped:(UIButton *)btn {
    _selectedLang = (btn.tag == 1) ? @"vi" : @"en";
    [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    [UIView animateWithDuration:0.18 animations:^{
        [self refreshSelectionVisuals];
    }];
}

-(void)refreshSelectionVisuals {
    BOOL isVi = [_selectedLang isEqualToString:@"vi"];
    _enCard.layer.borderColor = (!isVi ? kTintBlue : UIColor.clearColor).CGColor;
    _enCard.backgroundColor = !isVi ? [kTintBlue colorWithAlphaComponent:0.11] : kBgCardSubtle;
    _enCheck.alpha = !isVi ? 1.0 : 0.14;

    _viCard.layer.borderColor = (isVi ? kTintRed : UIColor.clearColor).CGColor;
    _viCard.backgroundColor = isVi ? [kTintRed colorWithAlphaComponent:0.11] : kBgCardSubtle;
    _viCheck.alpha = isVi ? 1.0 : 0.14;

    [_continueBtn setTitle:(isVi ? @"Tiếp tục" : @"Continue") forState:UIControlStateNormal];
}

-(void)continueTapped {
    [[[UINotificationFeedbackGenerator alloc] init] notificationOccurred:UINotificationFeedbackTypeSuccess];
    NSString *chosen = _selectedLang ?: @"en";
    sdvSetLauncherLanguage(chosen, YES);
    void (^done)(NSString *) = _onComplete;
    [self dismissViewControllerAnimated:YES completion:^{
        if (done) done(chosen);
    }];
}
@end

// ============================================================================
// COLOR UTILITIES & CLEAN STATIC STATUS DOT
// ============================================================================
static inline UIColor *sdvHexToUIColor(NSString *hex, UIColor *fallback) {
    if (![hex isKindOfClass:NSString.class]) return fallback ?: rgb(0x6B4423);
    NSString *s = [[hex stringByTrimmingCharactersInSet:NSCharacterSet.whitespaceAndNewlineCharacterSet] uppercaseString];
    if ([s hasPrefix:@"#"]) s = [s substringFromIndex:1];
    if (s.length != 6) return fallback ?: rgb(0x6B4423);
    unsigned int val = 0;
    NSScanner *sc = [NSScanner scannerWithString:s];
    if (![sc scanHexInt:&val]) return fallback ?: rgb(0x6B4423);
    return rgb((uint32_t)val);
}

static inline BOOL sdvColorIsLight(UIColor *col) {
    if (!col) return NO;
    CGFloat r = 0, g = 0, b = 0, a = 1;
    if (![col getRed:&r green:&g blue:&b alpha:&a]) return NO;
    return (0.299 * r + 0.587 * g + 0.114 * b) > 0.66;
}

static UIView *mkLivePulseDot(UIColor *color, CGFloat size, BOOL animate) {
    (void)animate;
    UIView *dot = [UIView new];
    dot.backgroundColor = color ?: kTintGreen;
    dot.layer.cornerRadius = size * 0.5;
    dot.translatesAutoresizingMaskIntoConstraints = NO;
    [dot.widthAnchor constraintEqualToConstant:size].active = YES;
    [dot.heightAnchor constraintEqualToConstant:size].active = YES;
    return dot;
}
