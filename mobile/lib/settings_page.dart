// SPDX-License-Identifier: AGPL-3.0-only
import 'dart:async';
import 'dart:convert';

import 'package:flutter/services.dart';
import 'package:material_ui/material_ui.dart';

import 'bridge.dart';
import 'guide_page.dart';
import 'home_page.dart';
import 'intro_page.dart';
import 'main.dart';
import 'pc_screen_page.dart';
import 'screen_page.dart';
import 'tv_install_page.dart';
import 'ui.dart';

/// Ayarlar sekmesi, iOS ayarları düzeninde: çeviri, altyazı bölgesi, TV'deki görünüm, konsol (PS5 ya da Xbox) ve hakkında.
class SettingsTab extends StatefulWidget {
  const SettingsTab({super.key, required this.setup, required this.onSetupChanged, required this.active});

  final SetupInfo setup;
  final Future<void> Function() onSetupChanged;

  /// Sekme ekranda mı? Arkadayken oyun görüntüsü istenmez.
  final bool active;

  @override
  State<SettingsTab> createState() => _SettingsTabState();
}

class _SettingsTabState extends State<SettingsTab> {
  static const languages = {
    'tr': 'Türkçe',
    'en': 'İngilizce',
    'de': 'Almanca',
    'fr': 'Fransızca',
    'es': 'İspanyolca',
    'it': 'İtalyanca',
    'pt': 'Portekizce',
    'ru': 'Rusça',
    'ar': 'Arapça',
    'ja': 'Japonca',
  };

  static const flags = {
    'tr': '🇹🇷',
    'en': '🇬🇧',
    'de': '🇩🇪',
    'fr': '🇫🇷',
    'es': '🇪🇸',
    'it': '🇮🇹',
    'pt': '🇵🇹',
    'ru': '🇷🇺',
    'ar': '🇸🇦',
    'ja': '🇯🇵',
  };

  static const placements = {
    'cover': 'Oyunun altyazısını örterek',
    'above': 'Oyunun altyazısının üstünde',
    'below': 'Oyunun altyazısının altında',
    'fixed': 'Ekranın altında sabit',
  };

  static const edges = {'top': 'Üst', 'bottom': 'Alt', 'left': 'Sol', 'right': 'Sağ'};
  static const defaultRegion = {'top': 0.62, 'bottom': 0.97, 'left': 0.14, 'right': 0.86};

  AppSettings? settings;
  final deepLController = TextEditingController();
  Uint8List? preview;
  Timer? saveTimer;
  Timer? previewTimer;

  /// Altyazı bölgesinde sürgünün ayarladığı kenar.
  String edge = 'top';

  @override
  void initState() {
    super.initState();
    load();
    // Bölge ayarlanırken oyun görüntüsü güncel kalsın.
    previewTimer = Timer.periodic(const Duration(seconds: 2), (_) => refreshPreview());
  }

  @override
  void dispose() {
    saveTimer?.cancel();
    previewTimer?.cancel();
    final current = settings;
    if (current != null) Bridge.saveSettings(current);
    deepLController.dispose();
    super.dispose();
  }

  Future<void> load() async {
    final loaded = await Bridge.settings();
    final image = await Bridge.snapshot(width: 640);
    if (!mounted) return;
    setState(() {
      settings = loaded;
      preview = image;
      deepLController.text = loaded.deepLKey;
    });
  }

  Future<void> refreshPreview() async {
    if (!mounted || !widget.active) return;
    final image = await Bridge.snapshot(width: 640);
    if (mounted && image != null) setState(() => preview = image);
  }

  /// Değişiklik hemen ekrana yansır; kaydetme sürgü sürüklenirken her adımda değil, kısa bir aradan sonra yapılır.
  void change(void Function(AppSettings) edit) {
    final current = settings;
    if (current == null) return;
    setState(() => edit(current));
    saveTimer?.cancel();
    saveTimer = Timer(const Duration(milliseconds: 300), () => Bridge.saveSettings(current));
  }

  void setRegion(String edge, double value) => change((s) {
        final region = s.region;
        region[edge] = value;
        // Bölge en az %5 yüksekliğinde ve genişliğinde kalır.
        if (edge == 'top' && region['bottom'] < value + 0.05) region['bottom'] = (value + 0.05).clamp(0.0, 1.0);
        if (edge == 'bottom' && region['top'] > value - 0.05) region['top'] = (value - 0.05).clamp(0.0, 1.0);
        if (edge == 'left' && region['right'] < value + 0.05) region['right'] = (value + 0.05).clamp(0.0, 1.0);
        if (edge == 'right' && region['left'] > value - 0.05) region['left'] = (value - 0.05).clamp(0.0, 1.0);
        s.json['region'] = region;
      });

  void setStyle(String key, Object value) => change((s) {
        final style = s.style;
        style[key] = value;
        s.json['style'] = style;
      });

  Future<void> pickLanguage(String key, String title) async {
    final picked = await showApplePicker(context, title: title, options: languages, selected: settings?.json[key] as String?, leading: flags);
    if (picked != null) change((s) => s.json[key] = picked);
  }

  Future<void> pickPlacement() async {
    final picked = await showApplePicker(context, title: 'Altyazının yeri', options: placements, selected: settings?.style['placement'] as String?);
    if (picked != null) setStyle('placement', picked);
  }

  Future<void> editGlossary() async {
    final current = settings;
    if (current == null) return;
    final text = await Navigator.of(context).push<String>(appleRoute((_) => GlossaryPage(initial: current.glossary)));
    if (text != null) change((s) => s.json['glossary'] = text);
  }

  Future<void> sendTest() async {
    await Bridge.testSubtitle();
    if (mounted) toast(context, 'Deneme altyazısı gönderildi.');
  }

  Future<void> confirmForget({required bool account}) async {
    final confirmed = await confirmApple(
      context,
      title: account ? 'PSN hesabı değiştirilsin mi?' : 'PS5 yeniden eşleştirilsin mi?',
      message: account
          ? 'Kayıtlı hesap ve PS5 eşleştirmesi silinir; kurulumu baştan yaparsın.'
          : 'Kayıtlı eşleştirme silinir; PS5\'teki "Cihaz Eşleştir" koduyla yeniden eşleştirirsin.',
      action: 'Sil ve Devam Et',
      destructive: true,
    );
    if (!confirmed) return;
    await Bridge.stop();
    if (account) {
      await Bridge.forgetAccount();
    } else {
      await Bridge.forgetConsole();
    }
    await widget.onSetupChanged();
  }

  /// Konsol türü değişir: çeviri durur; öbür konsolun kurulumu yapılmamışsa kurulum ekranı açılır.
  Future<void> pickConsoleKind() async {
    final current = widget.setup.isXbox ? 'xbox' : 'ps5';
    final picked = await showApplePicker(
      context,
      title: 'Konsol türü',
      options: const {'ps5': 'PlayStation 5', 'xbox': 'Xbox (Beta)'},
      selected: current,
    );
    if (picked == null || picked == current) return;
    await Bridge.stop();
    await Bridge.setConsoleKind(xbox: picked == 'xbox');
    await widget.onSetupChanged();
  }

  Future<void> confirmForgetXbox({required bool account}) async {
    final confirmed = await confirmApple(
      context,
      title: account ? 'Microsoft hesabından çıkılsın mı?' : 'Başka bir Xbox seçilsin mi?',
      message: account
          ? 'Giriş anahtarı bu telefondan silinir ve seçili Xbox unutulur; kurulumu baştan yaparsın.'
          : 'Seçili Xbox unutulur; hesabındaki Xbox\'lardan yeniden seçersin.',
      action: account ? 'Çık ve Devam Et' : 'Devam Et',
      destructive: account,
    );
    if (!confirmed) return;
    await Bridge.stop();
    if (account) {
      await Bridge.xboxSignOut();
    } else {
      await Bridge.xboxForgetConsole();
    }
    await widget.onSetupChanged();
  }

  void showIntro() {
    Navigator.of(context).push(appleRoute<void>((context) => IntroPage(replay: true, onDone: () async => Navigator.of(context).pop())));
  }

  Future<void> showLogs() async {
    final lines = await Bridge.logs();
    if (!mounted) return;
    final text = lines.isEmpty ? 'Henüz kayıt yok.' : lines.reversed.join('\n');
    showModalBottomSheet<void>(
      context: context,
      isScrollControlled: true,
      builder: (sheet) => DraggableScrollableSheet(
        expand: false,
        initialChildSize: 0.7,
        builder: (sheet, controller) => ListView(
          controller: controller,
          padding: const EdgeInsets.fromLTRB(20, 0, 20, 28),
          children: [
            Row(
              children: [
                const Expanded(child: Text('Günlük', style: Txt.title2)),
                TextButton(
                  onPressed: () {
                    Clipboard.setData(ClipboardData(text: text));
                    Navigator.of(sheet).pop();
                    toast(context, 'Günlük kopyalandı.');
                  },
                  child: const Text('Kopyala'),
                ),
              ],
            ),
            Text('Bir sorun olduğunda destek için bu kayıtları paylaşabilirsin.', style: Txt.footnote.copyWith(color: Tokens.textSecondary)),
            const SizedBox(height: 12),
            SelectableText(text, style: const TextStyle(fontFamily: 'monospace', fontSize: 12, color: Tokens.textSecondary, height: 1.45)),
          ],
        ),
      ),
    );
  }

  String get glossarySummary {
    final (terms, keep, problem) = GlossaryPage.inspect(settings?.glossary ?? '');
    if (problem != null) return 'Hatalı';
    if (terms + keep == 0) return 'Boş';
    return '${terms + keep} terim';
  }

  @override
  Widget build(BuildContext context) {
    final s = settings;
    if (s == null) return const Center(child: CupertinoActivityIndicator(radius: 14));
    final style = s.style;
    return LargeTitleList(
      title: 'Ayarlar',
      children: [
        // ---------------------------------------------------------------- Çeviri
        const GroupHeader('ÇEVİRİ'),
        Group(
          inset: 60,
          children: [
            Cell(
              icon: CupertinoIcons.gamecontroller_fill,
              iconColor: Tokens.indigo,
              title: 'Oyunun dili',
              value: '${flags[s.sourceLanguage] ?? ''} ${languages[s.sourceLanguage] ?? s.sourceLanguage}',
              chevron: true,
              onTap: () => pickLanguage('sourceLanguage', 'Oyunun dili'),
            ),
            Cell(
              icon: CupertinoIcons.globe,
              iconColor: Tokens.accent,
              title: 'Çeviri dili',
              value: '${flags[s.targetLanguage] ?? ''} ${languages[s.targetLanguage] ?? s.targetLanguage}',
              chevron: true,
              onTap: () => pickLanguage('targetLanguage', 'Çeviri dili'),
            ),
            if (s.sourceLanguage == 'en' && s.targetLanguage == 'tr')
              Cell(
                icon: CupertinoIcons.book_fill,
                iconColor: Tokens.warning,
                title: 'Terim sözlüğü',
                value: glossarySummary,
                chevron: true,
                onTap: editGlossary,
              ),
            if (s.sourceLanguage == 'en' && s.targetLanguage == 'tr')
              Cell(
                icon: CupertinoIcons.cube_box_fill,
                iconColor: Tokens.success,
                title: 'Oyun paketleri',
                subtitle: 'GTA V, RDR2, Elden Ring… satırları hazır Türkçesiyle',
                trailing: CupertinoSwitch(
                  value: s.packsEnabled,
                  activeTrackColor: Tokens.success,
                  onChanged: (value) => change((s) => s.json['packsEnabled'] = value),
                ),
              ),
          ],
        ),
        if (s.sourceLanguage == 'en' && s.targetLanguage == 'tr')
          const GroupFooter('Oyunun paketinde bulunan satır çeviri motoruna gitmeden paketteki Türkçesiyle gösterilir. '
              'Paketler topluluk çevirilerinden gelir ve haftada bir yenilenir.'),
        const GroupHeader('ÇEVİRİ MOTORU'),
        Group(
          children: [
            Cell(
              title: 'Google',
              subtitle: 'İnternet ister, anahtar gerekmez. Çoğu oyun için önerilir.',
              checked: s.engine == 'google',
              onTap: () => change((s) => s.json['engine'] = 'google'),
            ),
            Cell(
              title: 'DeepL',
              subtitle: 'Daha doğal cümleler; kendi DeepL API anahtarınla çalışır.',
              checked: s.engine == 'deepl',
              onTap: () => change((s) => s.json['engine'] = 'deepl'),
            ),
            if (s.engine == 'deepl')
              Padding(
                padding: const EdgeInsets.fromLTRB(16, 10, 16, 12),
                child: TextField(
                  controller: deepLController,
                  autocorrect: false,
                  decoration: const InputDecoration(hintText: 'DeepL API anahtarı'),
                  onChanged: (value) => change((s) => s.json['deepLKey'] = value.trim()),
                ),
              ),
            Cell(
              title: 'Cihazda',
              subtitle: 'İnternetsiz çalışır; kalitesi daha düşüktür. Dil modeli bir kez iner.',
              checked: s.engine == 'mlkit',
              onTap: () => change((s) => s.json['engine'] = 'mlkit'),
            ),
          ],
        ),
        const GroupFooter('İnternet koparsa çeviri kendiliğinden cihazdaki modele geçer. DeepL anahtarı boşsa ya da çalışmazsa Google kullanılır.'),

        // ---------------------------------------------------------------- Altyazı bölgesi
        const GroupHeader('ALTYAZI BÖLGESİ'),
        Glass(
          clip: true,
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              if (preview != null) RegionPreview(image: preview!, settings: s) else _RegionPlaceholder(settings: s),
              Padding(
                padding: const EdgeInsets.fromLTRB(14, 14, 14, 6),
                child: CupertinoSlidingSegmentedControl<String>(
                  groupValue: edge,
                  backgroundColor: Tokens.inset,
                  thumbColor: const Color(0xFF636366),
                  children: {
                    for (final entry in edges.entries)
                      entry.key: Padding(
                        padding: const EdgeInsets.symmetric(vertical: 7),
                        child: Text(entry.value, style: Txt.subhead.copyWith(fontFamily: 'Inter', color: Colors.white, fontWeight: FontWeight.w500)),
                      ),
                  },
                  onValueChanged: (value) => setState(() => edge = value ?? edge),
                ),
              ),
              Padding(
                padding: const EdgeInsets.fromLTRB(14, 0, 16, 4),
                child: Row(
                  children: [
                    Expanded(
                      child: CupertinoSlider(
                        value: s.regionValue(edge).clamp(0.0, 1.0),
                        activeColor: Tokens.accent,
                        onChanged: (value) => setRegion(edge, (value * 100).round() / 100),
                      ),
                    ),
                    SizedBox(
                      width: 46,
                      child: Text('%${(s.regionValue(edge) * 100).round()}', textAlign: TextAlign.end, style: Txt.body.copyWith(color: Tokens.textSecondary)),
                    ),
                  ],
                ),
              ),
              const Divider(),
              Cell(title: 'Varsayılana Dön', titleColor: Tokens.accent, onTap: () => change((s) => s.json['region'] = Map<String, dynamic>.from(defaultRegion))),
            ],
          ),
        ),
        const GroupFooter('Mavi çerçeveyi oyunun altyazısının çıktığı yere getir. Çerçeve dar olursa cümlenin başı ya da sonu kesilir.'),

        // ---------------------------------------------------------------- TV'de görünüm
        const GroupHeader('TV\'DE GÖRÜNÜM'),
        Group(
          children: [
            _ControlRow(
              title: 'Yazı boyutu',
              child: _Segmented(
                value: '${style['fontSize']}',
                items: const {'36': 'Küçük', '46': 'Orta', '58': 'Büyük', '72': 'Dev'},
                onChanged: (value) => setStyle('fontSize', int.parse(value)),
              ),
            ),
            _ControlRow(
              title: 'Yazı rengi',
              child: _Segmented(
                value: style['textColor'] as String,
                items: const {'white': 'Beyaz', 'yellow': 'Sarı'},
                onChanged: (value) => setStyle('textColor', value),
              ),
            ),
            Cell(
              title: 'Altyazının yeri',
              subtitle: placements[style['placement']] ?? '',
              chevron: true,
              onTap: pickPlacement,
            ),
            Padding(
              padding: const EdgeInsets.fromLTRB(16, 10, 16, 6),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: [
                  Row(
                    children: [
                      const Expanded(child: Text('Zemin koyuluğu', style: Txt.body)),
                      Text('%${style['background']}', style: Txt.body.copyWith(color: Tokens.textSecondary)),
                    ],
                  ),
                  CupertinoSlider(
                    value: (style['background'] as num).toDouble().clamp(0, 100),
                    max: 100,
                    divisions: 20,
                    activeColor: Tokens.accent,
                    onChanged: (value) => setStyle('background', value.round()),
                  ),
                ],
              ),
            ),
            Cell(
              title: 'Kalın yazı',
              trailing: CupertinoSwitch(value: style['bold'] as bool, activeTrackColor: Tokens.success, onChanged: (value) => setStyle('bold', value)),
            ),
            Cell(title: 'TV\'ye Deneme Altyazısı Gönder', titleColor: Tokens.accent, onTap: sendTest),
          ],
        ),

        // ---------------------------------------------------------------- TV uygulaması
        const GroupHeader('TV UYGULAMASI'),
        Group(
          inset: 60,
          children: [
            Cell(
              icon: CupertinoIcons.tv_fill,
              iconColor: Tokens.purple,
              title: 'TV Uygulamasını Kur',
              subtitle: 'LG ve Android TV\'ye telefondan; güncellemek için de',
              chevron: true,
              onTap: () => Navigator.of(context).push(appleRoute<void>((_) => const TvInstallPage())),
            ),
          ],
        ),

        // ---------------------------------------------------------------- İkinci ekran
        const GroupHeader('İKİNCİ EKRAN'),
        Group(
          inset: 60,
          children: [
            Cell(
              icon: CupertinoIcons.device_phone_landscape,
              iconColor: Tokens.teal,
              title: 'Bu Telefonda Göster',
              subtitle: 'Telefonun çevirisi büyük yazıyla, tam ekran',
              chevron: true,
              onTap: () => Navigator.of(context).push(appleRoute<void>((_) => const ScreenPage())),
            ),
            Cell(
              icon: CupertinoIcons.desktopcomputer,
              iconColor: Tokens.indigo,
              title: 'Bilgisayarın Altyazısını Göster',
              subtitle: 'Çeviriyi bilgisayar yapıyorsa telefon ekran olur',
              chevron: true,
              onTap: () => Navigator.of(context).push(appleRoute<void>((_) => const PcScreenPage())),
            ),
            Cell(
              icon: CupertinoIcons.book_fill,
              iconColor: Tokens.warning,
              title: 'TV\'m Desteklenmiyor',
              subtitle: 'Rehber: ikinci ekran ve diğer yollar',
              chevron: true,
              onTap: () => Navigator.of(context).push(appleRoute<void>((_) => const GuideChapterPage(index: unsupportedTvGuideChapter))),
            ),
          ],
        ),
        const GroupFooter('TV\'ne uygulama kurulamıyorsa çeviriyi TV\'nin altına koyduğun telefonda okursun.'),

        // ---------------------------------------------------------------- Konsol
        const GroupHeader('KONSOL'),
        Group(
          inset: 60,
          children: [
            Cell(
              icon: CupertinoIcons.arrow_right_arrow_left,
              iconColor: Tokens.indigo,
              title: 'Konsol türü',
              value: widget.setup.isXbox ? 'Xbox (Beta)' : 'PlayStation 5',
              chevron: true,
              onTap: pickConsoleKind,
            ),
          ],
        ),
        const GroupFooter('Oyun görüntüsünün alınacağı konsol. Değiştirince öbür konsolun kaydı silinmez.'),

        // ---------------------------------------------------------------- Xbox (Beta)
        if (widget.setup.isXbox) ...[
          const GroupHeader('XBOX'),
          Group(
            inset: 60,
            children: [
              Cell(
                icon: CupertinoIcons.gamecontroller_fill,
                iconColor: Tokens.gray,
                title: widget.setup.xboxConsoleName ?? 'Xbox',
                subtitle: 'Ev yayınıyla, Microsoft hesabınla',
                trailing: const Pill(text: 'Beta', color: Tokens.warning),
              ),
              Cell(
                icon: CupertinoIcons.book_fill,
                iconColor: Tokens.success,
                title: 'Xbox rehberi',
                chevron: true,
                onTap: () => Navigator.of(context).push(appleRoute<void>((_) => const GuideChapterPage(index: xboxGuideChapter))),
              ),
            ],
          ),
          const GroupFooter('Xbox desteği Beta. Xbox kapalıysa bağlantı kurulamayabilir; çeviriyi başlatmadan önce Xbox\'ı aç.'),
          const SizedBox(height: 14),
          Group(
            children: [
              Cell(title: 'Başka Xbox Seç', titleColor: Tokens.accent, onTap: () => confirmForgetXbox(account: false)),
              Cell(title: 'Microsoft Hesabından Çık', titleColor: Tokens.danger, onTap: () => confirmForgetXbox(account: true)),
            ],
          ),
        ],

        // ---------------------------------------------------------------- PS5
        if (!widget.setup.isXbox) ...[
        const GroupHeader('PS5'),
        Group(
          inset: 60,
          children: [
            Cell(
              icon: CupertinoIcons.gamecontroller_fill,
              iconColor: Tokens.gray,
              title: widget.setup.consoleName ?? 'PS5',
              subtitle: widget.setup.consoleHost ?? '',
              trailing: const Pill(text: 'Eşleşti', color: Tokens.success),
            ),
            Cell(
              icon: CupertinoIcons.power,
              iconColor: Tokens.success,
              title: 'Dinlenme modundan uyandır',
              trailing: CupertinoSwitch(
                value: s.autoWake,
                activeTrackColor: Tokens.success,
                onChanged: (value) => change((s) => s.json['autoWake'] = value),
              ),
            ),
          ],
        ),
        const GroupFooter('Çeviri başlarken PS5 dinlenme modundaysa açılır.'),
        const SizedBox(height: 14),
        Group(
          children: [
            Cell(title: 'PS5\'i Yeniden Eşleştir', titleColor: Tokens.accent, onTap: () => confirmForget(account: false)),
            Cell(title: 'PSN Hesabını Değiştir', titleColor: Tokens.danger, onTap: () => confirmForget(account: true)),
          ],
        ),
        ],

        // ---------------------------------------------------------------- Hakkında
        const GroupHeader('HAKKINDA'),
        Group(
          inset: 60,
          children: [
            Cell(icon: CupertinoIcons.play_circle_fill, iconColor: Tokens.purple, title: 'Tanıtımı Göster', chevron: true, onTap: showIntro),
            Cell(icon: CupertinoIcons.doc_text_fill, iconColor: Tokens.gray, title: 'Günlük', chevron: true, onTap: showLogs),
            Cell(
              icon: CupertinoIcons.info,
              iconColor: Tokens.accent,
              title: 'Sürüm',
              value: widget.setup.version.isEmpty ? '—' : widget.setup.version,
            ),
          ],
        ),
        const GroupFooter(
          'Oyun görüntüsü ve hesap bilgilerin telefonda kalır. Çevrimiçi motor seçiliyse yalnızca okunan altyazı metni çeviri '
          'servisine gönderilir.\n\nGameTranslator açık kaynaklıdır (AGPL-3.0). Sony, PlayStation, Microsoft ya da Xbox ile bağlantılı değildir.',
        ),
      ],
    );
  }
}

/// Başlığı üstte, denetimi altında olan satır (parçalı seçiciler için).
class _ControlRow extends StatelessWidget {
  const _ControlRow({required this.title, required this.child});

  final String title;
  final Widget child;

  @override
  Widget build(BuildContext context) {
    return Padding(
      padding: const EdgeInsets.fromLTRB(16, 12, 16, 12),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [Text(title, style: Txt.body), const SizedBox(height: 10), child],
      ),
    );
  }
}

/// iOS'un kayan parçalı seçicisi.
class _Segmented extends StatelessWidget {
  const _Segmented({required this.value, required this.items, required this.onChanged});

  final String value;
  final Map<String, String> items;
  final ValueChanged<String> onChanged;

  @override
  Widget build(BuildContext context) {
    return CupertinoSlidingSegmentedControl<String>(
      groupValue: items.containsKey(value) ? value : null,
      backgroundColor: Tokens.inset,
      thumbColor: const Color(0xFF636366),
      children: {
        for (final entry in items.entries)
          entry.key: Padding(
            padding: const EdgeInsets.symmetric(vertical: 7),
            child: Text(entry.value, style: Txt.subhead.copyWith(fontFamily: 'Inter', color: Colors.white, fontWeight: FontWeight.w500)),
          ),
      },
      onValueChanged: (next) {
        if (next != null) onChanged(next);
      },
    );
  }
}

/// Çeviri kapalıyken oyun görüntüsü yoktur; bölge boş bir ekran üstünde gösterilir.
class _RegionPlaceholder extends StatelessWidget {
  const _RegionPlaceholder({required this.settings});

  final AppSettings settings;

  @override
  Widget build(BuildContext context) {
    return AspectRatio(
      aspectRatio: 16 / 9,
      child: LayoutBuilder(
        builder: (context, constraints) => Stack(
          children: [
            Positioned.fill(child: Container(color: Colors.black)),
            Positioned(
              left: 0,
              right: 0,
              top: 18,
              child: Text('Çeviri açıkken burada oyun görüntüsü görünür.', textAlign: TextAlign.center, style: Txt.footnote.copyWith(color: Tokens.textSecondary)),
            ),
            Positioned(
              left: settings.regionValue('left') * constraints.maxWidth,
              top: settings.regionValue('top') * constraints.maxHeight,
              width: (settings.regionValue('right') - settings.regionValue('left')) * constraints.maxWidth,
              height: (settings.regionValue('bottom') - settings.regionValue('top')) * constraints.maxHeight,
              child: DecoratedBox(
                decoration: BoxDecoration(
                  border: Border.all(color: Tokens.accent, width: 1.5),
                  borderRadius: BorderRadius.circular(6),
                  color: Tokens.accent.withValues(alpha: 0.12),
                ),
              ),
            ),
          ],
        ),
      ),
    );
  }
}

/// Terim sözlüğü düzenleyicisi: bilgisayardaki sözlük dosyalarıyla aynı JSON biçimi.
class GlossaryPage extends StatefulWidget {
  const GlossaryPage({super.key, required this.initial});

  final String initial;

  static const example = '{\n  "terms": {\n    "Leviathan Axe": "Leviathan Baltası"\n  },\n  "keep": ["Kratos", "Atreus"]\n}';

  /// Sözlük metnindeki terim ve korunan ad sayısı; okunamıyorsa üçüncü değer sorunu söyler.
  static (int, int, String?) inspect(String text) {
    if (text.trim().isEmpty) return (0, 0, null);
    try {
      final root = jsonDecode(text);
      if (root is! Map) return (0, 0, 'Sözlük { ... } biçiminde olmalı.');
      final terms = root['terms'] is Map ? (root['terms'] as Map).values.whereType<String>().length : 0;
      final keep = root['keep'] is List ? (root['keep'] as List).whereType<String>().length : 0;
      return (terms, keep, null);
    } on FormatException {
      return (0, 0, 'Yazım hatası var: tırnak, virgül ve parantezleri kontrol et.');
    }
  }

  @override
  State<GlossaryPage> createState() => _GlossaryPageState();
}

class _GlossaryPageState extends State<GlossaryPage> {
  late final controller = TextEditingController(text: widget.initial);

  @override
  void dispose() {
    controller.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final (terms, keep, problem) = GlossaryPage.inspect(controller.text);
    final empty = controller.text.trim().isEmpty;
    return GlassScaffold(
      title: 'Terim Sözlüğü',
      actions: [
        TextButton(
          onPressed: problem == null ? () => Navigator.of(context).pop(controller.text.trim()) : null,
          child: const Text('Kaydet', style: TextStyle(fontWeight: FontWeight.w600)),
        ),
      ],
      body: ListView(
        padding: const EdgeInsets.fromLTRB(16, 8, 16, 28),
        children: [
          Padding(
            padding: const EdgeInsets.symmetric(horizontal: 4),
            child: Text(
              'Çevirinin yanlış çevirdiği özel adları ve oyun terimlerini burada sabitleyebilirsin. '
              '"terms" içindeki terimler yazdığın Türkçeyle çevrilir, "keep" içindeki adlar olduğu gibi kalır.',
              style: Txt.subhead.copyWith(color: Tokens.textSecondary),
            ),
          ),
          const SizedBox(height: 14),
          TextField(
            controller: controller,
            minLines: 10,
            maxLines: 22,
            autocorrect: false,
            enableSuggestions: false,
            onChanged: (_) => setState(() {}),
            style: const TextStyle(fontFamily: 'monospace', fontSize: 13.5, height: 1.45),
            decoration: InputDecoration(
              hintText: GlossaryPage.example,
              hintMaxLines: 8,
              border: OutlineInputBorder(borderRadius: BorderRadius.circular(20), borderSide: const BorderSide(color: Tokens.border)),
              enabledBorder: OutlineInputBorder(borderRadius: BorderRadius.circular(20), borderSide: const BorderSide(color: Tokens.border)),
            ),
          ),
          const SizedBox(height: 12),
          if (problem != null)
            Notice(icon: CupertinoIcons.exclamationmark_circle_fill, color: Tokens.danger, text: problem)
          else if (empty)
            Notice(
              icon: CupertinoIcons.wand_stars,
              text: 'Sözlük boş. Bir örnekle başlayıp kendi terimlerinle değiştirebilirsin.',
              action: TextButton(
                style: TextButton.styleFrom(padding: EdgeInsets.zero, minimumSize: const Size(0, 32)),
                onPressed: () => setState(() => controller.text = GlossaryPage.example),
                child: const Text('Örnek Ekle'),
              ),
            )
          else
            Notice(icon: CupertinoIcons.checkmark_circle_fill, color: Tokens.success, text: '$terms terim, $keep korunan ad okundu.'),
          const GroupFooter(
            'Bilgisayardaki GameTranslator sözlük dosyalarıyla aynı biçimdir; oradaki dosyanın içeriğini buraya yapıştırabilirsin. '
            'Yalnızca İngilizce → Türkçe çeviride kullanılır.',
          ),
        ],
      ),
    );
  }
}
