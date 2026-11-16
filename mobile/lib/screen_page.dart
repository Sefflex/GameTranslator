// SPDX-License-Identifier: AGPL-3.0-only
import 'dart:async';
import 'dart:math' as math;

import 'package:flutter/services.dart';
import 'package:material_ui/material_ui.dart';

import 'bridge.dart';
import 'l10n.dart';
import 'main.dart';
import 'ui.dart';

/// İkinci ekran: TV uygulaması kurulamayan (desteklenmeyen) TV'ler için çeviri, TV'nin altına konan telefonda siyah
/// zemin üstünde büyük yazıyla gösterilir. Görünüm ve davranış, tarayıcıda açılan /ekran sayfasıyla
/// (windows/.../Resources/second-screen.html) aynıdır.

/// Ekran açık kalır ve sistem çubukları gizlenir (ikinci ekran sayfaları açılırken).
Future<void> enterScreenMode() async {
  await Bridge.keepScreenOn(true);
  await SystemChrome.setEnabledSystemUIMode(SystemUiMode.immersiveSticky);
}

/// [enterScreenMode]'un geri alınması: ekran yeniden kararabilir, uygulamanın olağan kenardan kenara düzeni döner.
Future<void> leaveScreenMode() async {
  await Bridge.keepScreenOn(false);
  await SystemChrome.setEnabledSystemUIMode(SystemUiMode.edgeToEdge);
}

/// Ekranda duran satır ve üstündeki soluk önceki satır. /ekran sayfasındaki kurallar: aynı cümlenin uzamış okuması
/// öncekinin yerine geçer; yeni cümlede eskisi üstte soluk kalır; silinince ikisi de kalkar.
class SubtitleBoard {
  String line = '';
  String previous = '';

  /// Şu an ekranda satır var mı?
  bool visible = false;

  /// Önceki satır gösteriliyor mu?
  bool previousVisible = false;

  /// Bu oturumda en az bir satır gösterildi mi (bekleme yazısı yalnız ilk satırdan önce görünür)?
  bool everShown = false;

  void show(String text, {required bool replace, required bool keepPrevious}) {
    if (text.isEmpty) return hide();
    if (visible && line.isNotEmpty && !replace && text != line && keepPrevious) {
      previous = line;
      previousVisible = true;
    }
    line = text;
    visible = true;
    everShown = true;
  }

  void hide() {
    visible = false;
    previousVisible = false;
  }

  /// "Önceki satır" kapatılınca üstteki soluk satır hemen kalkar.
  void dropPrevious() => previousVisible = false;
}

/// Yazı ölçeği: A− ve A+ ile değişir, hatırlanır.
abstract final class ScreenScale {
  static const min = 0.5;
  static const max = 3.0;
  static const step = 1.15;

  static double clamp(double scale) => scale.clamp(min, max).toDouble();
  static double bigger(double scale) => clamp(scale * step);
  static double smaller(double scale) => clamp(scale / step);

  /// Satırın yazı boyu: ekranın kısa kenarına göre, yatay da dikey de okunur kalır.
  static double lineSize(Size screen, double scale) =>
      math.max(18, math.min(screen.width, screen.height * 1.6) * 0.075 * clamp(scale));

  /// Önceki (soluk) satırın yazı boyu.
  static double previousSize(Size screen, double scale) => math.max(13, lineSize(screen, scale) * 0.55);
}

/// Satırın ekranda kalacağı süre: çekirdeğin verdiği süre, en az 2,5 sn (/ekran sayfasıyla aynı).
Duration screenHold(int durationMs) => Duration(milliseconds: math.max(2500, durationMs));

/// "Bu telefonda göster": telefonun kendi çevirisi, tam ekran. Çeviri açıkken de kapalıyken de açılabilir; satırlar
/// çekirdekten TV'ye giden olaylarla aynı anda gelir ([Bridge.subtitles]).
class ScreenPage extends StatefulWidget {
  const ScreenPage({super.key});

  @override
  State<ScreenPage> createState() => _ScreenPageState();
}

class _ScreenPageState extends State<ScreenPage> {
  /// Düğmeler bu kadar sonra gizlenir; ekrana dokununca geri gelir.
  static const controlsFor = Duration(milliseconds: 4500);

  final board = SubtitleBoard();
  double scale = 1;
  bool keepPrevious = true;
  bool controls = true;
  EngineState state = const EngineState();
  StreamSubscription<SubtitleEvent>? subtitles;
  StreamSubscription<EngineState>? states;
  Timer? hideTimer;
  Timer? controlsTimer;

  @override
  void initState() {
    super.initState();
    enterScreenMode();
    Bridge.screenPrefs().then((prefs) {
      if (!mounted) return;
      setState(() {
        scale = ScreenScale.clamp(prefs.scale);
        keepPrevious = prefs.previous;
      });
    });
    Bridge.state().then((current) {
      if (mounted) setState(() => state = current);
    });
    states = Bridge.states.listen((next) {
      if (mounted) setState(() => state = next);
    });
    subtitles = Bridge.subtitles.listen(onSubtitle);
    wake();
  }

  @override
  void dispose() {
    subtitles?.cancel();
    states?.cancel();
    hideTimer?.cancel();
    controlsTimer?.cancel();
    leaveScreenMode();
    super.dispose();
  }

  void onSubtitle(SubtitleEvent event) {
    if (!mounted) return;
    hideTimer?.cancel();
    setState(() {
      if (event.clear) {
        board.hide();
      } else {
        board.show(event.text, replace: event.replace, keepPrevious: keepPrevious);
      }
    });
    if (board.visible) {
      hideTimer = Timer(screenHold(event.durationMs), () {
        if (mounted) setState(board.hide);
      });
    }
  }

  /// Düğmeleri gösterir ve gizlenme süresini baştan başlatır.
  void wake() {
    controlsTimer?.cancel();
    if (!controls) setState(() => controls = true);
    controlsTimer = Timer(controlsFor, () {
      if (mounted) setState(() => controls = false);
    });
  }

  void resize(double next) {
    setState(() => scale = next);
    Bridge.saveScreenPrefs(scale: next);
    wake();
  }

  void togglePrevious() {
    setState(() {
      keepPrevious = !keepPrevious;
      if (!keepPrevious) board.dropPrevious();
    });
    Bridge.saveScreenPrefs(previous: keepPrevious);
    wake();
  }

  bool get streaming => state.phase == 'streaming';
  bool get active => state.running || (state.phase != 'idle' && state.phase != 'failed');

  /// Satır yokken ortada duran soluk yazı; çeviri akarken ilk satırdan sonra ekran boş kalır.
  String? get idleText {
    if (board.visible) return null;
    if (streaming) return board.everShown ? null : t('screen.waiting');
    if (active) return t('screen.connecting');
    return t('screen.off.hint');
  }

  (String, Color) get status => streaming
      ? (t('screen.status.on'), Tokens.success)
      : active
          ? (t('screen.status.connecting'), Tokens.warning)
          : (t('screen.status.off'), Tokens.warning);

  @override
  Widget build(BuildContext context) {
    final (statusText, statusColor) = status;
    return Scaffold(
      backgroundColor: Colors.black,
      body: GestureDetector(
        behavior: HitTestBehavior.opaque,
        onTap: wake,
        child: SafeArea(
          child: Stack(
            fit: StackFit.expand,
            children: [
              SubtitleStage(board: board, scale: scale, idleText: idleText),
              // Üstte: çıkış ve durum.
              _Fading(
                visible: controls,
                child: Align(
                  alignment: Alignment.topCenter,
                  child: Padding(
                    padding: const EdgeInsets.fromLTRB(12, 10, 12, 0),
                    child: Row(
                      children: [
                        GlassIconButton(icon: CupertinoIcons.xmark, tooltip: t('screen.close'), onTap: () => Navigator.of(context).maybePop()),
                        Expanded(
                          child: Row(
                            mainAxisAlignment: MainAxisAlignment.center,
                            children: [
                              Container(width: 8, height: 8, decoration: BoxDecoration(color: statusColor, shape: BoxShape.circle)),
                              const SizedBox(width: 8),
                              Flexible(child: Text(statusText, style: Txt.footnote.copyWith(color: Tokens.gray))),
                            ],
                          ),
                        ),
                        // Durum yazısı ortada kalsın diye çıkış düğmesi kadar boşluk.
                        const SizedBox(width: 40),
                      ],
                    ),
                  ),
                ),
              ),
              // Altta: yazı boyu ve önceki satır.
              _Fading(
                visible: controls,
                child: Align(
                  alignment: Alignment.bottomCenter,
                  child: Padding(
                    padding: const EdgeInsets.fromLTRB(12, 0, 12, 12),
                    child: Wrap(
                      alignment: WrapAlignment.center,
                      spacing: 10,
                      runSpacing: 8,
                      children: [
                        _BarButton(label: 'A−', tooltip: t('screen.smaller'), onTap: () => resize(ScreenScale.smaller(scale))),
                        _BarButton(label: 'A+', tooltip: t('screen.bigger'), onTap: () => resize(ScreenScale.bigger(scale))),
                        _BarButton(label: keepPrevious ? t('screen.previous.on') : t('screen.previous.off'), onTap: togglePrevious),
                      ],
                    ),
                  ),
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

/// Satırın çizildiği alan: ortada beyaz satır, üstünde soluk önceki satır. Yazı ekran genişliğinde satır kırar (boşluksuz
/// Japonca, Çince ve Tayca da: satır sayısı sınırsızdır, kırpma yoktur); yine de sığmayan uzun satır o satır için
/// bütünüyle küçülür. Yazım yönü metnin kendisinden gelir ([dirOf]): Arapça, Farsça ve İbranice sağdan sola yazılır;
/// satır her durumda ortalıdır, sayfanın düzeni ve düğmeleri değişmez.
class SubtitleStage extends StatelessWidget {
  const SubtitleStage({super.key, required this.board, required this.scale, this.idleText});

  final SubtitleBoard board;
  final double scale;
  final String? idleText;

  @override
  Widget build(BuildContext context) {
    return LayoutBuilder(
      builder: (context, box) {
        final screen = box.biggest;
        final lineSize = ScreenScale.lineSize(screen, scale);
        final previousSize = ScreenScale.previousSize(screen, scale);
        final horizontal = screen.width * 0.05;
        final vertical = screen.height * 0.04;
        final idle = idleText;
        return Padding(
          padding: EdgeInsets.symmetric(horizontal: horizontal, vertical: vertical),
          child: Center(
            child: FittedBox(
              fit: BoxFit.scaleDown,
              child: SizedBox(
                width: math.max(1, screen.width - 2 * horizontal),
                child: Column(
                  mainAxisSize: MainAxisSize.min,
                  children: [
                    AnimatedOpacity(
                      duration: const Duration(milliseconds: 200),
                      opacity: board.previousVisible ? 1 : 0,
                      child: Padding(
                        padding: EdgeInsets.only(bottom: previousSize * 0.5),
                        child: Text(
                          board.previous,
                          key: const ValueKey('previous'),
                          textAlign: TextAlign.center,
                          textDirection: dirOf(board.previous),
                          softWrap: true,
                          overflow: TextOverflow.visible,
                          textScaler: TextScaler.noScaling,
                          style: TextStyle(color: Tokens.gray, fontSize: previousSize, fontWeight: FontWeight.w500, height: 1.25),
                        ),
                      ),
                    ),
                    if (idle != null)
                      Text(
                        idle,
                        key: const ValueKey('idle'),
                        textAlign: TextAlign.center,
                        textScaler: TextScaler.noScaling,
                        style: TextStyle(color: const Color(0xFF636366), fontSize: lineSize, fontWeight: FontWeight.w500, height: 1.22),
                      )
                    else
                      AnimatedOpacity(
                        duration: const Duration(milliseconds: 120),
                        opacity: board.visible ? 1 : 0,
                        child: Text(
                          board.line,
                          key: const ValueKey('line'),
                          textAlign: TextAlign.center,
                          textDirection: dirOf(board.line),
                          softWrap: true,
                          overflow: TextOverflow.visible,
                          textScaler: TextScaler.noScaling,
                          style: TextStyle(color: Colors.white, fontSize: lineSize, fontWeight: FontWeight.w600, height: 1.22),
                        ),
                      ),
                  ],
                ),
              ),
            ),
          ),
        );
      },
    );
  }
}

/// Birkaç saniye sonra kaybolan denetimler; gizliyken dokunuş almaz.
class _Fading extends StatelessWidget {
  const _Fading({required this.visible, required this.child});

  final bool visible;
  final Widget child;

  @override
  Widget build(BuildContext context) => IgnorePointer(
        ignoring: !visible,
        child: AnimatedOpacity(duration: const Duration(milliseconds: 250), opacity: visible ? 1 : 0, child: child),
      );
}

/// Alt çubuktaki düğme (iOS'un koyu, yuvarlak köşeli düğmesi).
class _BarButton extends StatelessWidget {
  const _BarButton({required this.label, required this.onTap, this.tooltip});

  final String label;
  final String? tooltip;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    return Tooltip(
      message: tooltip ?? '',
      child: Material(
        color: const Color(0xFF2C2C2E),
        borderRadius: BorderRadius.circular(12),
        clipBehavior: Clip.antiAlias,
        child: InkWell(
          onTap: onTap,
          child: ConstrainedBox(
            constraints: const BoxConstraints(minWidth: 52, minHeight: 44),
            child: Padding(
              padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 12),
              child: Text(label, textAlign: TextAlign.center, style: Txt.subhead.copyWith(fontWeight: FontWeight.w600, color: Colors.white)),
            ),
          ),
        ),
      ),
    );
  }
}
