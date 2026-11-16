// SPDX-License-Identifier: AGPL-3.0-only
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:gametranslator_mobile/bridge.dart';
import 'package:gametranslator_mobile/guide_page.dart';
import 'package:gametranslator_mobile/screen_page.dart';
import 'package:material_ui/material_ui.dart';

void main() {
  group('SubtitleBoard', () {
    test('new sentence keeps the old one as the faint previous line', () {
      final board = SubtitleBoard();
      board.show('Bir', replace: false, keepPrevious: true);
      expect((board.line, board.visible, board.previousVisible), ('Bir', true, false));
      board.show('İki', replace: false, keepPrevious: true);
      expect((board.line, board.previous, board.previousVisible), ('İki', 'Bir', true));
    });

    test('a longer reading of the same sentence replaces it', () {
      final board = SubtitleBoard();
      board.show('Nereye', replace: false, keepPrevious: true);
      board.show('Nereye gidiyorsun?', replace: true, keepPrevious: true);
      expect((board.line, board.previousVisible), ('Nereye gidiyorsun?', false));
      // Aynı satırın yeniden gelmesi (ekrana geri dönen altyazı) öncekini değiştirmez.
      board.show('Nereye gidiyorsun?', replace: false, keepPrevious: true);
      expect(board.previousVisible, false);
    });

    test('clear hides both lines and the next line starts fresh', () {
      final board = SubtitleBoard();
      board.show('Bir', replace: false, keepPrevious: true);
      board.show('İki', replace: false, keepPrevious: true);
      board.hide();
      expect((board.visible, board.previousVisible, board.everShown), (false, false, true));
      board.show('Üç', replace: false, keepPrevious: true);
      expect((board.line, board.visible, board.previousVisible), ('Üç', true, false));
    });

    test('previous line can be switched off', () {
      final board = SubtitleBoard();
      board.show('Bir', replace: false, keepPrevious: false);
      board.show('İki', replace: false, keepPrevious: false);
      expect(board.previousVisible, false);
      board.show('Üç', replace: false, keepPrevious: true);
      expect(board.previousVisible, true);
      board.dropPrevious();
      expect((board.previousVisible, board.visible), (false, true));
    });

    test('empty text clears', () {
      final board = SubtitleBoard()..show('Bir', replace: false, keepPrevious: true);
      board.show('', replace: false, keepPrevious: true);
      expect(board.visible, false);
    });
  });

  test('text size follows the short edge and stays within limits', () {
    const portrait = Size(400, 800);
    const landscape = Size(800, 400);
    expect(ScreenScale.lineSize(portrait, 1), closeTo(30, 0.01));
    expect(ScreenScale.lineSize(landscape, 1), closeTo(48, 0.01));
    expect(ScreenScale.previousSize(landscape, 1), closeTo(26.4, 0.01));
    expect(ScreenScale.lineSize(const Size(100, 100), 0.5), 18);
    expect(ScreenScale.bigger(1), closeTo(1.15, 1e-9));
    expect(ScreenScale.smaller(ScreenScale.bigger(1)), closeTo(1, 1e-9));
    expect(ScreenScale.bigger(2.9), 3);
    expect(ScreenScale.smaller(0.51), 0.5);
    expect(ScreenScale.clamp(99), 3);
    expect(screenHold(800), const Duration(milliseconds: 2500));
    expect(screenHold(15000), const Duration(seconds: 15));
  });

  test('subtitle events are decoded from the platform map', () {
    final shown = SubtitleEvent.fromMap(const {'type': 'subtitle', 'text': 'Merhaba', 'duration': 8000, 'replace': true});
    expect((shown.clear, shown.text, shown.durationMs, shown.replace), (false, 'Merhaba', 8000, true));
    expect(SubtitleEvent.fromMap(const {'type': 'clear'}).clear, true);
  });

  test('guide: new chapter is appended and existing chapter numbers are unchanged', () {
    final chapters = guideChapters(null);
    expect(chapters.length, 11);
    expect(chapters[unsupportedTvGuideChapter].title, 'TV\'m desteklenmiyor');
    expect(chapters[xboxGuideChapter].title, 'Xbox ile kullanım');
    expect(chapters[1].title, 'PS5\'i hazırla');
    expect(chapters[2].title, 'Telefonu PS5 ile eşleştir');
    expect(chapters[3].title, 'TV\'yi hazırla');
    expect(chapters[8].title, 'Sorun giderme');
  });

  group('SubtitleStage', () {
    Future<void> pump(WidgetTester tester, Size size, SubtitleBoard board, {double scale = 1, String? idle}) async {
      tester.view.physicalSize = size;
      tester.view.devicePixelRatio = 1;
      addTearDown(tester.view.reset);
      await tester.pumpWidget(MaterialApp(
        home: Scaffold(backgroundColor: Colors.black, body: SubtitleStage(board: board, scale: scale, idleText: idle)),
      ));
      await tester.pumpAndSettle();
    }

    final long = List.filled(40, 'Bu çok uzun bir altyazı satırıdır ve ekrana sığmayabilir.').join(' ');

    for (final size in const [Size(400, 800), Size(800, 400)]) {
      testWidgets('very long line is scaled down, never clipped (${size.width.toInt()}×${size.height.toInt()})', (tester) async {
        final board = SubtitleBoard()
          ..show('Önceki satır', replace: false, keepPrevious: true)
          ..show(long, replace: false, keepPrevious: true);
        await pump(tester, size, board, scale: 3);
        expect(tester.takeException(), isNull);
        final screen = Offset.zero & size;
        final line = tester.getRect(find.byKey(const ValueKey('line')));
        final previous = tester.getRect(find.byKey(const ValueKey('previous')));
        expect(screen.contains(line.topLeft) && screen.contains(line.bottomRight - const Offset(0.01, 0.01)), true, reason: '$line');
        expect(screen.contains(previous.topLeft), true, reason: '$previous');
        expect(previous.bottom <= line.top + 0.01, true);
      });
    }

    testWidgets('short line keeps its full size and the idle text replaces it', (tester) async {
      final board = SubtitleBoard()..show('Merhaba', replace: false, keepPrevious: true);
      await pump(tester, const Size(800, 400), board);
      expect(tester.getSize(find.byKey(const ValueKey('line'))).height, closeTo(48 * 1.22, 1));
      await pump(tester, const Size(800, 400), SubtitleBoard(), idle: 'Çeviri bekleniyor…');
      expect(find.text('Çeviri bekleniyor…'), findsOneWidget);
      expect(find.byKey(const ValueKey('line')), findsNothing);
    });
  });

  group('ScreenPage', () {
    const bridge = MethodChannel('gt/bridge');
    final calls = <MethodCall>[];
    final chrome = <String>[];
    MockStreamHandlerEventSink? subtitles;
    MockStreamHandlerEventSink? states;

    setUp(() {
      calls.clear();
      chrome.clear();
      final messenger = TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
      messenger.setMockMethodCallHandler(bridge, (call) async {
        calls.add(call);
        return switch (call.method) {
          'getScreenPrefs' => {'scale': 1.0, 'previous': true},
          'getState' => {'phase': 'streaming', 'running': true},
          _ => null,
        };
      });
      messenger.setMockMethodCallHandler(SystemChannels.platform, (call) async {
        if (call.method == 'SystemChrome.setEnabledSystemUIMode') chrome.add(call.arguments as String);
        return null;
      });
    });

    Future<void> open(WidgetTester tester) async {
      // Akış taklitleri testin kendi (sahte saatli) bölgesinde kurulur; yoksa olaylar pump ile ilerlemez.
      tester.binding.defaultBinaryMessenger.setMockStreamHandler(
        const EventChannel('gt/subtitles'),
        MockStreamHandler.inline(onListen: (_, events) {
          subtitles = events;
        }, onCancel: (_) {
          subtitles = null;
        }),
      );
      tester.binding.defaultBinaryMessenger.setMockStreamHandler(
        const EventChannel('gt/events'),
        MockStreamHandler.inline(onListen: (_, events) {
          states = events;
        }, onCancel: (_) {
          states = null;
        }),
      );
      tester.view.physicalSize = const Size(800, 400);
      tester.view.devicePixelRatio = 1;
      addTearDown(tester.view.reset);
      await tester.pumpWidget(const MaterialApp(home: ScreenPage()));
      await tester.pump();
      await tester.pump();
    }

    Future<void> close(WidgetTester tester) async {
      await tester.pumpWidget(const SizedBox());
      await tester.pump();
    }

    double opacityOf(WidgetTester tester, Finder child) =>
        tester.widget<AnimatedOpacity>(find.ancestor(of: child, matching: find.byType(AnimatedOpacity)).first).opacity;

    testWidgets('keeps the screen on and hides system bars while open, restores both on exit', (tester) async {
      await open(tester);
      expect(calls.where((c) => c.method == 'keepScreenOn').map((c) => c.arguments), [true]);
      expect(chrome, ['SystemUiMode.immersiveSticky']);
      expect(subtitles, isNotNull);
      await close(tester);
      expect(calls.where((c) => c.method == 'keepScreenOn').map((c) => c.arguments), [true, false]);
      expect(chrome, ['SystemUiMode.immersiveSticky', 'SystemUiMode.edgeToEdge']);
      expect(subtitles, isNull);
    });

    testWidgets('shows lines as they arrive, clears on clear and after the hold time', (tester) async {
      await open(tester);
      expect(find.text('Çeviri bekleniyor…'), findsOneWidget);
      subtitles!.success({'type': 'subtitle', 'text': 'Merhaba', 'duration': 15000, 'replace': false});
      await tester.pump();
      await tester.pump();
      expect(find.text('Merhaba'), findsOneWidget);
      expect(find.text('Çeviri bekleniyor…'), findsNothing);
      subtitles!.success({'type': 'subtitle', 'text': 'Nasılsın?', 'duration': 3000, 'replace': false});
      await tester.pump();
      await tester.pump();
      expect(opacityOf(tester, find.text('Nasılsın?')), 1);
      expect(opacityOf(tester, find.text('Merhaba')), 1);
      subtitles!.success({'type': 'clear'});
      await tester.pump();
      await tester.pump();
      expect(opacityOf(tester, find.text('Nasılsın?')), 0);
      expect(opacityOf(tester, find.text('Merhaba')), 0);
      subtitles!.success({'type': 'subtitle', 'text': 'Kısa', 'duration': 3000, 'replace': false});
      await tester.pump();
      await tester.pump();
      expect(opacityOf(tester, find.text('Kısa')), 1);
      await tester.pump(const Duration(milliseconds: 3100));
      expect(opacityOf(tester, find.text('Kısa')), 0);
      await close(tester);
    });

    testWidgets('controls hide after a few seconds, come back on tap, and choices are saved', (tester) async {
      await open(tester);
      expect(opacityOf(tester, find.text('A+')), 1);
      await tester.pump(const Duration(milliseconds: 4600));
      expect(opacityOf(tester, find.text('A+')), 0);
      // Gizliyken düğmeye denk gelen dokunuş düğmeyi çalıştırmaz, yalnızca denetimleri geri getirir.
      await tester.tapAt(tester.getCenter(find.text('A+')));
      await tester.pump();
      expect(opacityOf(tester, find.text('A+')), 1);
      expect(calls.where((c) => c.method == 'setScreenPrefs'), isEmpty);
      await tester.tap(find.text('A+'));
      await tester.pump();
      final saved = calls.lastWhere((c) => c.method == 'setScreenPrefs').arguments as Map;
      expect(saved['scale'], closeTo(1.15, 1e-9));
      expect(saved.containsKey('previous'), false);
      await tester.tap(find.text('Önceki satır: açık'));
      await tester.pump();
      expect(find.text('Önceki satır: kapalı'), findsOneWidget);
      expect((calls.lastWhere((c) => c.method == 'setScreenPrefs').arguments as Map)['previous'], false);
      expect(find.byTooltip('Kapat'), findsOneWidget);
      await close(tester);
    });

    testWidgets('says so when translation is off', (tester) async {
      await open(tester);
      states!.success({'phase': 'idle', 'running': false});
      await tester.pump();
      await tester.pump();
      expect(find.text('Çeviri kapalı'), findsOneWidget);
      expect(find.textContaining('Başlatmak için ana ekrana dön.'), findsOneWidget);
      await close(tester);
    });
  });
}
