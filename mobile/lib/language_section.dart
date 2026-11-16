// SPDX-License-Identifier: AGPL-3.0-only
// "Uygulama dili", "Çeviri dili" ve "Oyunun dili": Ayarlar'ın en üstünde ve kurulumun ilk ekranında aynı satırlar.
import 'package:material_ui/material_ui.dart';

import 'bridge.dart';
import 'l10n.dart';
import 'languages.dart';
import 'main.dart';
import 'ui.dart';

/// Arayüz dili seçenekleri: Otomatik ve her tablonun kendi adı.
Map<String, String> uiLanguageOptions() => {
      'auto': t('lang.auto'),
      for (final code in L10n.tables.keys) code: L10n.nameOf(code),
    };

Map<String, String> targetLanguageOptions() => {for (final lang in Languages.targets) lang.code: lang.label};

/// Üç satır: uygulama dili (hemen değişir), çeviri dili ve oyunun dili. [change] ayarı değiştirip kaydeder.
class LanguageSection extends StatelessWidget {
  const LanguageSection({super.key, required this.settings, required this.change});

  final AppSettings settings;
  final void Function(void Function(AppSettings) edit) change;

  Future<void> pickUi(BuildContext context) async {
    final picked = await showApplePicker(context, title: t('lang.app'), options: uiLanguageOptions(), selected: settings.uiLanguage);
    if (picked == null) return;
    change((s) => s.json['uiLanguage'] = picked);
    L10n.apply(picked);
  }

  Future<void> pickTarget(BuildContext context) async {
    final picked =
        await showApplePicker(context, title: t('lang.target'), options: targetLanguageOptions(), selected: settings.targetLanguage);
    if (picked != null) change((s) => s.json['targetLanguage'] = picked);
  }

  Future<void> pickSource(BuildContext context) async {
    final picked = await showApplePicker(
      context,
      title: t('lang.source'),
      options: {for (final code in Languages.sources) code: Languages.label(code)},
      selected: settings.sourceLanguage,
    );
    if (picked != null) change((s) => s.json['sourceLanguage'] = picked);
  }

  @override
  Widget build(BuildContext context) {
    final ui = settings.uiLanguage;
    final group = Group(
      inset: 60,
      children: [
        Cell(
          key: const ValueKey('lang-app'),
          icon: CupertinoIcons.textformat,
          iconColor: Tokens.gray,
          title: t('lang.app'),
          value: ui == 'auto' ? t('lang.auto_value', [L10n.nameOf(L10n.lang)]) : L10n.nameOf(ui),
          chevron: true,
          onTap: () => pickUi(context),
        ),
        Cell(
          key: const ValueKey('lang-target'),
          icon: CupertinoIcons.globe,
          iconColor: Tokens.accent,
          title: t('lang.target'),
          value: Languages.label(settings.targetLanguage),
          chevron: true,
          onTap: () => pickTarget(context),
        ),
        Cell(
          key: const ValueKey('lang-source'),
          icon: CupertinoIcons.gamecontroller_fill,
          iconColor: Tokens.indigo,
          title: t('lang.source'),
          value: Languages.label(settings.sourceLanguage),
          chevron: true,
          onTap: () => pickSource(context),
        ),
      ],
    );
    // İlk kurulumda çeviri dili telefonun dilidir; oyunun dili (varsayılan İngilizce) ile aynı olabilir.
    if (settings.sourceLanguage != settings.targetLanguage) return group;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        group,
        const SizedBox(height: 10),
        Notice(
          key: const ValueKey('lang-same'),
          icon: CupertinoIcons.exclamationmark_circle_fill,
          color: Tokens.warning,
          text: t('lang.same', [Languages.local(settings.targetLanguage)]),
        ),
      ],
    );
  }
}

/// Kurulum ekranı için: ayarları kendisi okur ve her değişikliği hemen kaydeder.
class SetupLanguageSection extends StatefulWidget {
  const SetupLanguageSection({super.key});

  @override
  State<SetupLanguageSection> createState() => _SetupLanguageSectionState();
}

class _SetupLanguageSectionState extends State<SetupLanguageSection> {
  AppSettings? settings;

  @override
  void initState() {
    super.initState();
    Bridge.settings().then((loaded) {
      if (mounted) setState(() => settings = loaded);
    }, onError: (_) {});
  }

  void change(void Function(AppSettings) edit) {
    final current = settings;
    if (current == null) return;
    setState(() => edit(current));
    Bridge.saveSettings(current);
  }

  @override
  Widget build(BuildContext context) {
    final current = settings;
    if (current == null) return const SizedBox.shrink();
    return LanguageSection(settings: current, change: change);
  }
}
