using System.Text.Json;
using System.Text.Json.Serialization;
using KeePassXCCardPrint.Platforms;
using System.Globalization;

namespace KeePassXCCardPrint.Services;

// Serializable physical dimensions, typography, decorations, and reverse-side settings.
public sealed class CardAppearance
{
    [JsonPropertyName("width_mm")] public double WidthMm { get; set; } = 62.0;
    [JsonPropertyName("height_mm")] public double HeightMm { get; set; } = 86.0;
    [JsonIgnore] internal int ApplicationQrDensity { get; set; }
    [JsonPropertyName("archive_qr_size_mm")] public double ArchiveQrSizeMm { get; set; } = 50;
    [JsonPropertyName("archive_scope")] public string ArchiveScope { get; set; } = "full";
    [JsonPropertyName("archive_field_names")] public string ArchiveFieldNames { get; set; } = "";
    [JsonPropertyName("archive_attachments")] public bool ArchiveAttachments { get; set; } = false;
    [JsonPropertyName("archive_history")] public bool ArchiveHistory { get; set; } = false;
    [JsonPropertyName("archive_custom_icons")] public bool ArchiveCustomIcons { get; set; } = false;
    [JsonPropertyName("archive_one_record")] public bool ArchiveOneRecord { get; set; } = false;
    [JsonPropertyName("archive_show_username")] public bool ArchiveShowUserName { get; set; } = false;
    [JsonPropertyName("archive_show_url")] public bool ArchiveShowUrl { get; set; } = false;
    [JsonPropertyName("archive_show_modified")] public bool ArchiveShowModified { get; set; } = false;
    [JsonPropertyName("archive_show_qr_info")] public bool ArchiveShowQrInfo { get; set; } = true;
    [JsonPropertyName("density")] public string Density { get; set; } = "normal";
    [JsonPropertyName("style")] public string Style { get; set; } = "archive";
    private string _secretFont = "Atkinson Hyperlegible Mono";
    [JsonPropertyName("secret_font")]
    public string SecretFont
    {
        get => _secretFont;
        set => _secretFont = string.IsNullOrWhiteSpace(value) ? "Atkinson Hyperlegible Mono" : value;
    }
    [JsonPropertyName("title_font")] public string TitleFont { get; set; } = "Segoe UI";
    [JsonPropertyName("label_font")] public string LabelFont { get; set; } = "Segoe UI";
    [JsonPropertyName("title_weight")] public string TitleWeight { get; set; } = "700";
    [JsonPropertyName("label_weight")] public string LabelWeight { get; set; } = "400";
    [JsonPropertyName("title_size_pt")] public double TitleSizePt { get; set; } = 9.5;
    [JsonPropertyName("label_size_pt")] public double LabelSizePt { get; set; } = 6.1;
    [JsonPropertyName("value_size_pt")] public double ValueSizePt { get; set; } = 8.0;
    [JsonPropertyName("value_weight")] public string ValueWeight { get; set; } = "400";
    [JsonPropertyName("value_tracking_pt")] public double ValueTrackingPt { get; set; } = 0.0;
    [JsonPropertyName("footer_size_pt")] public double FooterSizePt { get; set; } = 5.6;
    [JsonPropertyName("line_spacing")] public double LineSpacing { get; set; } = 1.08;
    [JsonPropertyName("field_gap_pt")] public double FieldGapPt { get; set; } = 1.15;
    [JsonPropertyName("adaptive_field_gaps")] public bool AdaptiveFieldGaps { get; set; } = true;
    [JsonPropertyName("adaptive_gap_max_mm")] public double AdaptiveGapMaxMm { get; set; } = 3.0;
    [JsonPropertyName("padding_mm")] public double PaddingMm { get; set; } = 2.9;
    // 0 = auto: header height follows its contents. Otherwise minimum visual height in millimetres.
    [JsonPropertyName("header_height_mm")] public double HeaderHeightMm { get; set; } = 0.0;
    [JsonPropertyName("header_top_mm")] public double HeaderTopMm { get; set; } = 2.5;
    [JsonPropertyName("header_gap_mm")] public double HeaderGapMm { get; set; } = 4.1;
    [JsonPropertyName("footer_height_mm")] public double FooterHeightMm { get; set; } = 5.0;
    // Zero keeps the default inset; positive values move footer text and its rule
    // closer to the card's lower edge without changing horizontal padding.
    [JsonPropertyName("footer_bottom_shift_mm")] public double FooterBottomShiftMm { get; set; } = 0.0;
    // Keep at least 0.5 mm of paper under footer text when possible.
    [JsonIgnore] public double FooterMaximumBottomShiftMm =>
        double.IsFinite(PaddingMm) ? Math.Max(0, PaddingMm - 0.5) : 0;
    [JsonIgnore] public double FooterBottomInsetMm =>
        Math.Max(0, PaddingMm-Math.Clamp(FooterBottomShiftMm,0,FooterMaximumBottomShiftMm));
    [JsonPropertyName("frame_width_pt")] public double FrameWidthPt { get; set; } = 0.3;
    [JsonPropertyName("corner_radius_mm")] public double CornerRadiusMm { get; set; } = 1.0;
    [JsonPropertyName("title_align")] public string TitleAlign { get; set; } = "left";
    // Header composition: group may be on the left or above the title.
    [JsonPropertyName("header_group_show")] public bool HeaderGroupShow { get; set; } = false;
    [JsonPropertyName("header_group_position")] public string HeaderGroupPosition { get; set; } = "top";
    [JsonPropertyName("header_group_font")] public string HeaderGroupFont { get; set; } = "Segoe UI";
    [JsonPropertyName("header_group_size_pt")] public double HeaderGroupSizePt { get; set; } = 6.2;
    [JsonPropertyName("header_group_weight")] public string HeaderGroupWeight { get; set; } = "500";
    [JsonPropertyName("header_group_color")] public string HeaderGroupColor { get; set; } = "#53616E";
    [JsonPropertyName("header_group_gap_mm")] public double HeaderGroupGapMm { get; set; } = 0.75;
    [JsonPropertyName("header_group_column_pct")] public int HeaderGroupColumnPct { get; set; } = 30;
    [JsonPropertyName("header_group_align")] public string HeaderGroupAlign { get; set; } = "left";
    [JsonPropertyName("header_accent_width_mm")] public double HeaderAccentWidthMm { get; set; } = 0.75;

    // UUID always uses the full Guid internally. Only the printed prefix is configurable.
    [JsonPropertyName("footer_uuid_show")] public bool FooterUuidShow { get; set; } = true;
    [JsonPropertyName("footer_uuid_length")] public int FooterUuidLength { get; set; } = 12;
    [JsonPropertyName("footer_uuid_separators")] public string FooterUuidSeparators { get; set; } = "none";
    [JsonPropertyName("footer_uuid_uppercase")] public bool FooterUuidUppercase { get; set; } = true;
    [JsonPropertyName("footer_uuid_prefix")] public bool FooterUuidPrefix { get; set; } = true;
    [JsonPropertyName("footer_uuid_size_pt")] public double FooterUuidSizePt { get; set; } = 5.6;
    [JsonPropertyName("footer_uuid_weight")] public string FooterUuidWeight { get; set; } = "400";
    [JsonPropertyName("footer_uuid_color")] public string FooterUuidColor { get; set; } = "#53616E";
    [JsonPropertyName("footer_date_format")] public string FooterDateFormat { get; set; } = "yyyy-MM-dd";
    [JsonPropertyName("footer_date_size_pt")] public double FooterDateSizePt { get; set; } = 5.6;
    [JsonPropertyName("footer_date_weight")] public string FooterDateWeight { get; set; } = "400";
    [JsonPropertyName("footer_date_color")] public string FooterDateColor { get; set; } = "#53616E";
    [JsonPropertyName("entry_icon_mode")] public string EntryIconMode { get; set; } = "custom";
    [JsonPropertyName("entry_icon_size_mm")] public double EntryIconSizeMm { get; set; } = 5.0;
    [JsonPropertyName("labels_position")] public string LabelsPosition { get; set; } = "above";
    [JsonPropertyName("label_column_pct")] public int LabelColumnPct { get; set; } = 29;
    [JsonPropertyName("labels_upper")] public bool LabelsUpper { get; set; } = true;
    [JsonPropertyName("section_headings")] public bool SectionHeadings { get; set; } = false;
    [JsonPropertyName("section_rules")] public bool SectionRules { get; set; } = true;
    [JsonPropertyName("header_fill")] public bool HeaderFill { get; set; } = true;
    [JsonPropertyName("header_accent")] public bool HeaderAccent { get; set; } = true;
    [JsonPropertyName("recovery_columns")] public int RecoveryColumns { get; set; } = 2;
    [JsonPropertyName("recovery_checkboxes")] public bool RecoveryCheckboxes { get; set; } = true;
    [JsonPropertyName("recovery_autosize")] public bool RecoveryAutosize { get; set; } = true;
    [JsonPropertyName("recovery_min_font_pt")] public double RecoveryMinFontPt { get; set; } = 5.5;
    [JsonPropertyName("recovery_max_font_pt")] public double RecoveryMaxFontPt { get; set; } = 11.0;
    [JsonPropertyName("continuation_repeat_label")] public bool ContinuationRepeatLabel { get; set; } = true;
    [JsonPropertyName("otp_compact")] public bool OtpCompact { get; set; } = true;
    [JsonPropertyName("background_color")] public string BackgroundColor { get; set; } = "#FFFFFF";
    [JsonPropertyName("ink_color")] public string InkColor { get; set; } = "#1A2B40";
    [JsonPropertyName("muted_color")] public string MutedColor { get; set; } = "#53616E";
    [JsonPropertyName("accent_color")] public string AccentColor { get; set; } = "#36618D";
    [JsonPropertyName("header_color")] public string HeaderColor { get; set; } = "#F4F7FA";
    [JsonPropertyName("rule_color")] public string RuleColor { get; set; } = "#CCD5E0";
    [JsonPropertyName("border_color")] public string BorderColor { get; set; } = "#C1C8D0";
    [JsonPropertyName("mark_zero")] public bool MarkZero { get; set; } = true;
    [JsonPropertyName("print_username")] public bool PrintUsername { get; set; } = true;
    [JsonPropertyName("print_password")] public bool PrintPassword { get; set; } = true;
    [JsonPropertyName("print_url")] public bool PrintUrl { get; set; } = true;
    [JsonPropertyName("print_notes")] public bool PrintNotes { get; set; } = true;
    [JsonPropertyName("print_custom")] public bool PrintCustom { get; set; } = true;
    [JsonPropertyName("show_date")] public bool ShowDate { get; set; } = true;
    [JsonPropertyName("crop_marks")] public bool CropMarks { get; set; } = true;
    [JsonPropertyName("cut_guide_mode")] public string CutGuideMode { get; set; } = "cross";
    [JsonPropertyName("cut_cross_size_mm")] public double CutCrossSizeMm { get; set; } = 1.6;
    [JsonPropertyName("cut_cross_width_pt")] public double CutCrossWidthPt { get; set; } = 0.3;
    [JsonPropertyName("frame")] public bool Frame { get; set; } = true;
    [JsonPropertyName("print_group")] public bool PrintGroup { get; set; } = false;
    [JsonPropertyName("short_fit_min_pct")] public int ShortFitMinPct { get; set; } = 78;
    [JsonPropertyName("split_boost_pct")] public int SplitBoostPct { get; set; } = 115;
    [JsonPropertyName("notes_size_pt")] public double NotesSizePt { get; set; } = 6.5;
    [JsonPropertyName("notes_mode")] public string NotesMode { get; set; } = "normal";
    [JsonPropertyName("notes_alignment")] public string NotesAlignment { get; set; } = "left";
    [JsonPropertyName("notes_hyphenation")] public bool NotesHyphenation { get; set; }
    [JsonPropertyName("notes_hyphen_language")] public string NotesHyphenLanguage { get; set; } = "auto";
    [JsonPropertyName("group_long_values")] public bool GroupLongValues { get; set; } = false;
    [JsonPropertyName("group_size")] public int GroupSize { get; set; } = 4;
    [JsonPropertyName("group_min_length")] public int GroupMinLength { get; set; } = 12;
    [JsonPropertyName("group_spaces")] public double GroupSpaces { get; set; } = 1.0;
    [JsonPropertyName("password_group_mode")] public string PasswordGroupMode { get; set; } = "auto";
    [JsonPropertyName("entry_icon_print_mode")] public string EntryIconPrintMode { get; set; } = "original";
    [JsonPropertyName("duplex_enabled")] public bool DuplexEnabled { get; set; } = false;
    [JsonPropertyName("duplex_continuation")] public bool DuplexContinuation { get; set; } = true;
    [JsonPropertyName("duplex_back_fill")] public string DuplexBackFill { get; set; } = "design";
    [JsonPropertyName("duplex_combine_different")] public bool DuplexCombineDifferent { get; set; } = false;
    [JsonPropertyName("duplex_back_style")] public string DuplexBackStyle { get; set; } = "minimal";
    [JsonPropertyName("duplex_back_background")] public string DuplexBackBackground { get; set; } = "clean";
    [JsonPropertyName("duplex_back_language")] public string DuplexBackLanguage { get; set; } = "ru";
    [JsonPropertyName("duplex_flip")] public string DuplexFlip { get; set; } = "long";
    [JsonPropertyName("duplex_back_offset_x_mm")] public double DuplexBackOffsetXMm { get; set; } = 0.0;
    [JsonPropertyName("duplex_back_offset_y_mm")] public double DuplexBackOffsetYMm { get; set; } = 0.0;
    [JsonPropertyName("totp_qr_enabled")] public bool TotpQrEnabled { get; set; } = false;
    [JsonPropertyName("totp_qr_position")] public string TotpQrPosition { get; set; } = "center";
    [JsonPropertyName("totp_qr_height_mm")] public double TotpQrHeightMm { get; set; } = 28.0;
    [JsonPropertyName("totp_qr_min_height_mm")] public double TotpQrMinHeightMm { get; set; } = 14.0;

    // Decorative backgrounds are inherited unless a given side overrides them.
    // Never store decrypted entry data in these options.
    [JsonPropertyName("card_bg_pattern")] public string CardBgPattern { get; set; } = "clean";
    [JsonPropertyName("card_bg_gray")] public double CardBgGray { get; set; } = 0;
    [JsonPropertyName("card_bg_contrast")] public double CardBgContrast { get; set; } = 30;
    [JsonPropertyName("front_bg_override")] public bool FrontBgOverride { get; set; } = false;
    [JsonPropertyName("front_bg_pattern")] public string FrontBgPattern { get; set; } = "clean";
    [JsonPropertyName("front_bg_gray")] public double FrontBgGray { get; set; } = 0;
    [JsonPropertyName("front_bg_contrast")] public double FrontBgContrast { get; set; } = 30;
    [JsonPropertyName("back_bg_override")] public bool BackBgOverride { get; set; } = false;
    // Existing duplex_back_background is reused as the custom data-back pattern.
    [JsonPropertyName("back_bg_gray")] public double BackBgGray { get; set; } = 0;
    [JsonPropertyName("back_bg_contrast")] public double BackBgContrast { get; set; } = 30;
    [JsonPropertyName("empty_back_bg_source")] public string EmptyBackBgSource { get; set; } = "back";
    [JsonPropertyName("empty_back_bg_pattern")] public string EmptyBackBgPattern { get; set; } = "clean";
    [JsonPropertyName("empty_back_bg_gray")] public double EmptyBackBgGray { get; set; } = 0;
    [JsonPropertyName("empty_back_bg_contrast")] public double EmptyBackBgContrast { get; set; } = 30;
    [JsonPropertyName("empty_back_show_header")] public bool EmptyBackShowHeader { get; set; } = false;
    [JsonPropertyName("empty_back_show_footer")] public bool EmptyBackShowFooter { get; set; } = true;
    [JsonPropertyName("empty_back_show_art")] public bool EmptyBackShowArt { get; set; } = true;
    // Defaults inherit the original title/label typography and language-specific point sizes.
    // Zero size selects the original automatic point size for the chosen reverse language.
    [JsonPropertyName("back_caption_title_font")] public string BackCaptionTitleFont { get; set; } = "inherit";
    [JsonPropertyName("back_caption_title_size_pt")] public double BackCaptionTitleSizePt { get; set; } = 0;
    [JsonPropertyName("back_caption_title_weight")] public string BackCaptionTitleWeight { get; set; } = "inherit";
    [JsonPropertyName("back_caption_subtitle_font")] public string BackCaptionSubtitleFont { get; set; } = "inherit";
    [JsonPropertyName("back_caption_subtitle_size_pt")] public double BackCaptionSubtitleSizePt { get; set; } = 0;
    [JsonPropertyName("back_caption_subtitle_weight")] public string BackCaptionSubtitleWeight { get; set; } = "inherit";
    [JsonPropertyName("empty_back_show_icon")] public bool EmptyBackShowIcon { get; set; } = true;
    [JsonPropertyName("empty_back_show_frame")] public bool EmptyBackShowFrame { get; set; } = false;
    [JsonPropertyName("back_art_icon")] public string BackArtIcon { get; set; } = "lock";
    [JsonPropertyName("back_art_icon_size_mm")] public double BackArtIconSizeMm { get; set; } = 13;
    [JsonPropertyName("back_art_icon_color")] public string BackArtIconColor { get; set; } = "#455364";
    [JsonPropertyName("back_art_text_gap_mm")] public double BackArtTextGapMm { get; set; } = 4.0;
    [JsonPropertyName("back_art_icon_opacity")] public double BackArtIconOpacity { get; set; } = 75;
    [JsonPropertyName("back_art_icon_position")] public string BackArtIconPosition { get; set; } = "top";
    [JsonPropertyName("back_rules_style")] public string BackRulesStyle { get; set; } = "original";
    [JsonPropertyName("back_rules_width_mm")] public double BackRulesWidthMm { get; set; } = 34;
    [JsonPropertyName("back_rules_thickness_mm")] public double BackRulesThicknessMm { get; set; } = .18;
    [JsonPropertyName("back_rules_gap_mm")] public double BackRulesGapMm { get; set; } = 2.35;
    [JsonPropertyName("back_rules_opacity")] public double BackRulesOpacity { get; set; } = 100;

    // Color references are per-element; old JSON that lacks these members keeps
    // its original visual defaults. Palette values themselves remain literal HEX.
    [JsonPropertyName("frame_color")] public string FrameColor { get; set; } = "inherit";
    [JsonPropertyName("title_color")] public string TitleColor { get; set; } = "inherit";
    [JsonPropertyName("page_badge_text_color")] public string PageBadgeTextColor { get; set; } = "inherit";
    [JsonPropertyName("page_badge_background_color")] public string PageBadgeBackgroundColor { get; set; } = "#E5EBF2";
    [JsonPropertyName("page_badge_show")] public bool PageBadgeShow { get; set; } = true;
    [JsonPropertyName("page_badge_font")] public string PageBadgeFont { get; set; } = "inherit";
    [JsonPropertyName("page_badge_weight")] public string PageBadgeWeight { get; set; } = "inherit";
    [JsonPropertyName("page_badge_fill_mode")] public string PageBadgeFillMode { get; set; } = "auto";
    [JsonPropertyName("auth_badge_show")] public bool AuthBadgeShow { get; set; } = true;
    [JsonPropertyName("auth_badge_font")] public string AuthBadgeFont { get; set; } = "inherit";
    [JsonPropertyName("auth_badge_size_pt")] public double AuthBadgeSizePt { get; set; } = 5.5;
    [JsonPropertyName("auth_badge_weight")] public string AuthBadgeWeight { get; set; } = "600";
    [JsonPropertyName("auth_badge_text_color")] public string AuthBadgeTextColor { get; set; } = "inherit";
    [JsonPropertyName("auth_badge_fill")] public bool AuthBadgeFill { get; set; }
    [JsonPropertyName("auth_badge_background_color")] public string AuthBadgeBackgroundColor { get; set; } = "#E5EBF2";
    [JsonPropertyName("header_info_align")] public string HeaderInfoAlign { get; set; } = "center";
    [JsonPropertyName("header_info_vertical")] public string HeaderInfoVertical { get; set; } = "center";
    [JsonPropertyName("header_info_gap_mm")] public double HeaderInfoGapMm { get; set; } = .5;
    [JsonPropertyName("header_info_title_gap_mm")] public double HeaderInfoTitleGapMm { get; set; } = 1.2;
    [JsonPropertyName("entry_icon_tint_color")] public string EntryIconTintColor { get; set; } = "#202B38";
    [JsonPropertyName("palette_icon_color_mode")] public string PaletteIconColorMode { get; set; } = "original";
    [JsonPropertyName("entry_icon_color_mode")] public string EntryIconColorMode { get; set; } = "inherit";
    [JsonPropertyName("entry_icon_background_color")] public string EntryIconBackgroundColor { get; set; } = "inherit";
    [JsonPropertyName("header_fill_color")] public string HeaderFillColor { get; set; } = "inherit";
    [JsonPropertyName("header_accent_color")] public string HeaderAccentColor { get; set; } = "inherit";
    [JsonPropertyName("header_rule_color")] public string HeaderRuleColor { get; set; } = "inherit";
    [JsonPropertyName("field_label_color")] public string FieldLabelColor { get; set; } = "inherit";
    [JsonPropertyName("field_value_color")] public string FieldValueColor { get; set; } = "inherit";
    [JsonPropertyName("password_color")] public string PasswordColor { get; set; } = "inherit";
    [JsonPropertyName("notes_color")] public string NotesColor { get; set; } = "inherit";
    [JsonPropertyName("section_heading_color")] public string SectionHeadingColor { get; set; } = "inherit";
    [JsonPropertyName("field_rule_color")] public string FieldRuleColor { get; set; } = "inherit";
    [JsonPropertyName("footer_rule_color")] public string FooterRuleColor { get; set; } = "inherit";
    [JsonPropertyName("recovery_value_color")] public string RecoveryValueColor { get; set; } = "inherit";
    [JsonPropertyName("recovery_checkbox_color")] public string RecoveryCheckboxColor { get; set; } = "inherit";
    [JsonPropertyName("otp_label_color")] public string OtpLabelColor { get; set; } = "inherit";
    [JsonPropertyName("otp_value_color")] public string OtpValueColor { get; set; } = "inherit";
    [JsonPropertyName("otp_meta_color")] public string OtpMetaColor { get; set; } = "inherit";
    [JsonPropertyName("back_caption_title_color")] public string BackCaptionTitleColor { get; set; } = "inherit";
    [JsonPropertyName("back_caption_subtitle_color")] public string BackCaptionSubtitleColor { get; set; } = "inherit";
    [JsonPropertyName("back_rules_color")] public string BackRulesColor { get; set; } = "#777777";
    [JsonPropertyName("front_background_color")] public string FrontBackgroundColor { get; set; } = "inherit";
    [JsonPropertyName("back_background_color")] public string BackBackgroundColor { get; set; } = "inherit";
    [JsonPropertyName("empty_back_background_color")] public string EmptyBackBackgroundColor { get; set; } = "inherit";

    // Clamp the geometry and shading inputs before rendering.
    internal void NormalizeHeaderFooter()
    {
        static double Safe(double value,double fallback,double min,double max) =>
            double.IsFinite(value) ? Math.Clamp(value,min,max) : fallback;
        ArchiveQrSizeMm=Safe(ArchiveQrSizeMm,50,30,50);
        ArchiveScope=ArchiveScope is "printed" or "selected" ? ArchiveScope : "full";
        ArchiveFieldNames ??= "";
        HeaderHeightMm=Safe(HeaderHeightMm,0,0,50);
        HeaderTopMm=Safe(HeaderTopMm,2.5,.9,20);
        HeaderGapMm=Safe(HeaderGapMm,4.1,0,40);
        AuthBadgeSizePt=Safe(AuthBadgeSizePt,5.5,2,15);
        HeaderInfoGapMm=Safe(HeaderInfoGapMm,.5,0,10);
        HeaderInfoTitleGapMm=Safe(HeaderInfoTitleGapMm,1.2,0,10);
        if(HeaderInfoAlign is not ("left" or "center" or "right"))HeaderInfoAlign="center";
        if(HeaderInfoVertical is not ("top" or "center" or "bottom"))HeaderInfoVertical="center";
        if(PageBadgeFillMode is not ("auto" or "on" or "off"))PageBadgeFillMode="auto";
        if(string.IsNullOrWhiteSpace(PageBadgeFont))PageBadgeFont="inherit";
        if(string.IsNullOrWhiteSpace(AuthBadgeFont))AuthBadgeFont="inherit";
        if(PageBadgeWeight!="inherit")PageBadgeWeight=FontWeights.Normalize(PageBadgeWeight);
        if(AuthBadgeWeight!="inherit")AuthBadgeWeight=FontWeights.Normalize(AuthBadgeWeight);
        FooterHeightMm=Safe(FooterHeightMm,5,2,20);
        FooterBottomShiftMm=Safe(FooterBottomShiftMm,0,0,FooterMaximumBottomShiftMm);
        HeaderGroupSizePt=Safe(HeaderGroupSizePt,6.2,2,24);
        HeaderGroupGapMm=Safe(HeaderGroupGapMm,.75,0,10);
        HeaderGroupColumnPct=Math.Clamp(HeaderGroupColumnPct,15,55);
        HeaderAccentWidthMm=Safe(HeaderAccentWidthMm,.75,.2,3);
        FooterUuidLength=Math.Clamp(FooterUuidLength,4,32);
        FooterUuidSizePt=Safe(FooterUuidSizePt,5.6,2,18);
        FooterDateSizePt=Safe(FooterDateSizePt,5.6,2,18);
        CardBgGray=Safe(CardBgGray,0,0,100);
        CardBgContrast=Safe(CardBgContrast,30,0,100);
        FrontBgGray=Safe(FrontBgGray,0,0,100);
        FrontBgContrast=Safe(FrontBgContrast,30,0,100);
        BackBgGray=Safe(BackBgGray,0,0,100);
        BackBgContrast=Safe(BackBgContrast,30,0,100);
        EmptyBackBgGray=Safe(EmptyBackBgGray,0,0,100);
        EmptyBackBgContrast=Safe(EmptyBackBgContrast,30,0,100);
        BackCaptionTitleSizePt=Safe(BackCaptionTitleSizePt,0,0,18);
        BackCaptionSubtitleSizePt=Safe(BackCaptionSubtitleSizePt,0,0,18);
        if (BackCaptionTitleSizePt>0) BackCaptionTitleSizePt=Math.Max(2,BackCaptionTitleSizePt);
        if (BackCaptionSubtitleSizePt>0) BackCaptionSubtitleSizePt=Math.Max(2,BackCaptionSubtitleSizePt);
        BackArtIconSizeMm=Safe(BackArtIconSizeMm,13,4,28);
        BackArtTextGapMm=Safe(BackArtTextGapMm,4,2,12);
        BackArtIconOpacity=Safe(BackArtIconOpacity,75,0,100);
        BackRulesWidthMm=Safe(BackRulesWidthMm,34,8,55);
        BackRulesThicknessMm=Safe(BackRulesThicknessMm,.18,.05,1);
        BackRulesGapMm=Safe(BackRulesGapMm,2.35,.1,8);
        BackRulesOpacity=Safe(BackRulesOpacity,100,0,100);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(CardAppearance))]
[JsonSerializable(typeof(string))]
internal partial class CardAppearanceJsonContext : JsonSerializerContext { }

public static class CardAppearanceStore
{
    private static string FilePath => SettingsLocation.FilePath("appearance.json");
    public static bool HasSavedAppearance => File.Exists(FilePath);
    public static CardAppearance Load()
    {
        try
        {
            if (File.Exists(FilePath) && new FileInfo(FilePath).Length < 256_000)
                return Normalized(JsonSerializer.Deserialize(ConfigurationFile.ReadAllBytes(FilePath, 255_999),
                    CardAppearanceJsonContext.Default.CardAppearance));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }
    public static bool ContentEquals(CardAppearance left, CardAppearance right) =>
        JsonSerializer.SerializeToUtf8Bytes(left, CardAppearanceJsonContext.Default.CardAppearance)
            .AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(right, CardAppearanceJsonContext.Default.CardAppearance));

    private static CardAppearance Normalized(CardAppearance? appearance)
    {
        var result = appearance ?? new();
        result.NormalizeHeaderFooter();
        return result;
    }
    public static void Save(CardAppearance model)
    {
        model.NormalizeHeaderFooter();
        var path = FilePath;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(model, CardAppearanceJsonContext.Default.CardAppearance);
        ConfigurationFile.Write(path, bytes);
    }
    public static IReadOnlyList<string> Templates()
    {
        var dir = Path.Combine(SettingsLocation.DirectoryPath, "templates");
        return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.json").OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray() : [];
    }

    // Mapping is part of every personal print template. Missing rules use
    // normal field inference, not the retired global mapping.json file.
    internal static Dictionary<string, FieldRule> ReadTemplateMapping(string path)
    {
        var folder = Path.GetFullPath(Path.Combine(SettingsLocation.DirectoryPath, "templates")) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(path).StartsWith(folder, PlatformServices.Current.FileNameComparison))
            throw new IOException("Template is outside the personal template directory.");
        if (new FileInfo(path).Length > 2_000_000) throw new InvalidDataException("Template too large.");
        using var doc = JsonDocument.Parse(ConfigurationFile.ReadAllBytes(path, 2_000_000));
        return ParseMapping(doc.RootElement);
    }

    internal static Dictionary<string, FieldRule> ParseMapping(JsonElement template)
    {
        if (!template.TryGetProperty("mapping", out var mapping))
            return new(StringComparer.OrdinalIgnoreCase);
        if (mapping.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Template field mapping must be an object.");
        var result = mapping.Deserialize(VaultJsonContext.Default.DictionaryStringFieldRule)
            ?? throw new InvalidDataException("Invalid template field mapping.");
        var cleaned = new Dictionary<string, FieldRule>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, rule) in result)
        {
            if (string.IsNullOrWhiteSpace(key) || rule is null)
                throw new InvalidDataException("Invalid template field rule.");
            cleaned.Add(key.Trim().ToLowerInvariant(), FieldMappingDefaults.Normalize(rule));
        }
        return cleaned;
    }

    // Load mapping from exactly the active full template. Built-in mapping is
    // regenerated on startup from its immutable preset, never from mapping.json.
    internal static Dictionary<string, FieldRule> ReadActiveTemplateMapping()
    {
        try
        {
            var name = ReadActivePersonalTemplate();
            if (name is null)
            {
                var code = Load().Style;
                return CardAppearancePresets.CreateMapping(code is "archive" or "technical" or "table"
                    ? code : "archive");
            }
            var path = Templates().FirstOrDefault(p => string.Equals(Path.GetFileName(p), name,
                PlatformServices.Current.FileNameComparison));
            return path is null ? CardAppearancePresets.CreateMapping("archive") : ReadTemplateMapping(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException)
        { return CardAppearancePresets.CreateMapping("archive"); }
    }
    // Use the embedded template display name rather than its on-disk filename.
    public static string ReadTemplateName(string path)
    {
        if (new FileInfo(path).Length > 2_000_000) throw new InvalidDataException("Template too large.");
        using var doc = JsonDocument.Parse(ConfigurationFile.ReadAllBytes(path, 2_000_000));
        var root = doc.RootElement;
        if (!root.TryGetProperty("format", out var format) ||
            format.GetString() != "KeePassCardPrint-template-v1" ||
            !root.TryGetProperty("settings", out var settings) ||
            settings.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Unsupported template format.");
        if (root.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(name.GetString()))
            return name.GetString()!;
        return Path.GetFileNameWithoutExtension(path);
    }
    public static CardAppearance ReadTemplate(string path)
    {
        if (!Path.GetFullPath(path).StartsWith(Path.GetFullPath(Path.Combine(SettingsLocation.DirectoryPath, "templates")) + Path.DirectorySeparatorChar, PlatformServices.Current.FileNameComparison))
            throw new IOException("Шаблон должен находиться в каталоге templates.");
        if (new FileInfo(path).Length > 2_000_000) throw new IOException("Файл шаблона слишком велик.");
        using var doc = JsonDocument.Parse(ConfigurationFile.ReadAllBytes(path, 2_000_000));
        if (doc.RootElement.TryGetProperty("format", out var format) &&
            format.GetString() == "KeePassCardPrint-template-v1" &&
            doc.RootElement.TryGetProperty("settings", out var settings))
            return Normalized(settings.Deserialize(CardAppearanceJsonContext.Default.CardAppearance));
        throw new InvalidDataException("Неподдерживаемый шаблон оформления.");
    }
    // The selection file stores only a relative PERSONAL filename, never a path
    // to an arbitrary location and never a built-in preset name.
    private static string SelectionPath => SettingsLocation.FilePath("appearance-template-source.json");
    public static string? ReadActivePersonalTemplate()
    {
        try
        {
            if (!File.Exists(SelectionPath) || new FileInfo(SelectionPath).Length > 512) return null;
            var file = JsonSerializer.Deserialize(ConfigurationFile.ReadAllBytes(SelectionPath, 512), CardAppearanceJsonContext.Default.String);
            if (file is null || file != Path.GetFileName(file) || !file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return null;
            return Templates().Select(p => Path.GetFileName(p)).FirstOrDefault(x => string.Equals(x, file, PlatformServices.Current.FileNameComparison));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
    }
    public static void SaveActivePersonalTemplate(string? filename)
    {
        if (filename is not null && (filename != Path.GetFileName(filename) ||
             !filename.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Invalid personal template filename.");
        var path = SelectionPath;
        if (filename is null) { ConfigurationFile.Delete(path); return; }
        ConfigurationFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(filename, CardAppearanceJsonContext.Default.String));
    }

    private static string TemplatesDirectory => Path.Combine(SettingsLocation.DirectoryPath, "templates");
    private static string EnsurePersonalPath(string path)
    {
        var folder = Path.GetFullPath(TemplatesDirectory) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(folder, PlatformServices.Current.FileNameComparison) ||
            !full.EndsWith(".json", PlatformServices.Current.FileNameComparison))
            throw new IOException("Можно сохранять только собственные шаблоны в папке templates.");
        return full;
    }
    private static string MakeEnvelope(string name, CardAppearance model, Dictionary<string, FieldRule> mapping) =>
        "{\"format\":\"KeePassCardPrint-template-v1\",\"name\":" +
        JsonSerializer.Serialize(name, CardAppearanceJsonContext.Default.String) +
        ",\"settings\":" + JsonSerializer.Serialize(model, CardAppearanceJsonContext.Default.CardAppearance) +
        ",\"mapping\":" + JsonSerializer.Serialize(mapping, VaultJsonContext.Default.DictionaryStringFieldRule) + "}";

    internal static bool IsValidPersonalTemplateName(string? name)
    {
        if (name is null) return false;
        name = name.Trim();
        return name.Length is >= 1 and <= 64 && !name.EndsWith('.') &&
            !name.Any(c => !(char.IsLetterOrDigit(c) || c is ' ' or '-' or '_')) &&
            !new[] { "CON", "PRN", "AUX", "NUL" }.Contains(name, StringComparer.OrdinalIgnoreCase) &&
            !((name.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
              name.Length == 4 && char.IsDigit(name[3]));
    }

    // New personal copies cannot overwrite existing templates.
    public static string CreatePersonalTemplate(string name, CardAppearance model, Dictionary<string, FieldRule> mapping)
    {
        name = name.Trim();
        if (!IsValidPersonalTemplateName(name))
            throw new ArgumentException("Имя шаблона: 1–64 символа, буквы, цифры, пробелы, - или _.");
        var dir = TemplatesDirectory;
        Directory.CreateDirectory(dir);
        if (Directory.EnumerateFiles(dir,"*.json").Any(file =>
            string.Equals(Path.GetFileNameWithoutExtension(file), name, PlatformServices.Current.FileNameComparison)))
            throw new IOException("Шаблон с таким именем уже существует. Укажите другое имя.");
        var path = Path.Combine(dir, name + ".json");
        ConfigurationFile.WriteText(path, MakeEnvelope(name, model, mapping), overwrite: false);
        return path;
    }

    // Only a verified personal template path may be overwritten. The public
    // built-in presets have no files, and cannot be passed to this method.
    public static void UpdatePersonalTemplate(string path, CardAppearance model, Dictionary<string, FieldRule> mapping)
    {
        path = EnsurePersonalPath(path);
        if (!File.Exists(path)) throw new FileNotFoundException("Пользовательский шаблон не найден.", path);
        var name = ReadTemplateName(path);
        ConfigurationFile.WriteText(path, MakeEnvelope(name, model, mapping), overwrite: true);
    }

    // A rename keeps the complete saved template (front, reverse and mapping).
    // Never rename an arbitrary file outside the currently selected settings root.
    public static string RenamePersonalTemplate(string path, string newName)
    {
        path = EnsurePersonalPath(path);
        newName = newName.Trim();
        if (!IsValidPersonalTemplateName(newName))
            throw new ArgumentException("Имя шаблона: 1–64 символа, буквы, цифры, пробелы, - или _.");
        if (!File.Exists(path)) throw new FileNotFoundException("Пользовательский шаблон не найден.", path);
        var currentName = ReadTemplateName(path);
        if (string.Equals(currentName, newName, StringComparison.Ordinal)) return path;

        var target = Path.Combine(TemplatesDirectory, newName + ".json");
        var samePath = string.Equals(path, target, PlatformServices.Current.FileNameComparison);
        if (!samePath && Directory.EnumerateFiles(TemplatesDirectory, "*.json").Any(file =>
                !string.Equals(file, path, PlatformServices.Current.FileNameComparison) &&
                string.Equals(Path.GetFileNameWithoutExtension(file), newName,
                    PlatformServices.Current.FileNameComparison)))
            throw new IOException("Шаблон с таким именем уже существует. Укажите другое имя.");

        // Read and validate the saved file, never an in-memory unsaved draft.
        var model = ReadTemplate(path);
        var mapping = ReadTemplateMapping(path);
        var active = string.Equals(ReadActivePersonalTemplate(), Path.GetFileName(path),
            PlatformServices.Current.FileNameComparison);
        lock (ConfigurationFile.SyncRoot)
        {
            if (samePath)
            {
                ConfigurationFile.WriteText(path, MakeEnvelope(newName, model, mapping));
                return path;
            }
            ConfigurationFile.WriteText(target, MakeEnvelope(newName, model, mapping), overwrite: false);
            try
            {
                if (active) SaveActivePersonalTemplate(Path.GetFileName(target));
            }
            catch
            {
                ConfigurationFile.Delete(target); // Original file is still intact.
                throw;
            }
            ConfigurationFile.Delete(path);
            return target;
        }
    }

    public static void DeletePersonalTemplate(string path)
    {
        lock (ConfigurationFile.SyncRoot)
        {
            path = EnsurePersonalPath(path);
            if (!File.Exists(path)) throw new FileNotFoundException("Пользовательский шаблон не найден.", path);
            var active = string.Equals(ReadActivePersonalTemplate(), Path.GetFileName(path),
                PlatformServices.Current.FileNameComparison);
            ConfigurationFile.Delete(path);
            if (active) SaveActivePersonalTemplate(null);
        }
    }
}
