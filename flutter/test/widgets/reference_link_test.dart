import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:provider/provider.dart';
import 'package:selfkept/models/assistant.dart';
import 'package:selfkept/models/insight.dart';
import 'package:selfkept/models/reference.dart';
import 'package:selfkept/utils/open_url.dart';
import 'package:selfkept/widgets/insight_card.dart';
import 'package:selfkept/widgets/reference_link.dart';

import '../helpers/fake_api_client.dart';
import '../helpers/pump.dart';

void main() {
  const url =
      'https://box.example.ts.net:10112/content/mdwiki_en_all_maxi_2025-11/Ferritin';

  group('Reference.maybe', () {
    test('reads camelCase and PascalCase keys', () {
      final camel = Reference.maybe({
        'source': 'WikiMed',
        'title': 'Ferritin',
        'url': url,
      })!;
      final pascal = Reference.maybe({
        'Source': 'WikiMed',
        'Title': 'Ferritin',
        'Url': url,
      })!;
      expect(camel.title, 'Ferritin');
      expect(camel.link, Uri.parse(url));
      expect(pascal.title, 'Ferritin');
      expect(pascal.link, Uri.parse(url));
    });

    test('is null without a title, and has no link without an address', () {
      expect(Reference.maybe(null), isNull);
      expect(Reference.maybe({'title': ' '}), isNull);
      final bare = Reference.maybe({'title': 'Ferritin', 'url': null})!;
      expect(bare.link, isNull);
      expect(bare.source, 'WikiMed');
    });

    test(
      'comes through on messages, done events, brief items and insights',
      () {
        final ref = {
          'source': 'WikiMed',
          'title': 'Sleep deprivation',
          'url': url,
        };
        expect(
          AssistantMessage.fromJson({
            'id': 'm1',
            'role': 'assistant',
            'content': 'Hi.',
            'reference': ref,
          }).reference?.title,
          'Sleep deprivation',
        );
        expect(
          DoneEvent.fromJson({
            'conversationId': 'c',
            'messageId': 'm',
            'userMessageId': 'u',
            'origin': 'model',
            'text': 'Hi.',
            'reference': ref,
          }).reference?.title,
          'Sleep deprivation',
        );
        expect(
          BriefItem.fromJson({
            'kind': 'insight',
            'text': 'x',
            'learnMore': ref,
          }).learnMore?.title,
          'Sleep deprivation',
        );
        expect(
          Insight.fromJson({
            ...Fixtures.insight(severity: 'watch'),
            'learnMore': ref,
          }).learnMore?.title,
          'Sleep deprivation',
        );
        expect(
          Insight.fromJson(Fixtures.insight(severity: 'watch')).learnMore,
          isNull,
        );
      },
    );
  });

  Widget host(Widget child, ThemeData theme, List<Uri> opened) =>
      Provider<UrlOpener>.value(
        value: (uri) async {
          opened.add(uri);
          return true;
        },
        child: MaterialApp(
          theme: theme,
          home: Scaffold(body: child),
        ),
      );

  testBothThemes('a reply link says From WikiMed and opens the article', (
    tester,
    theme,
  ) async {
    final opened = <Uri>[];
    await tester.pumpWidget(
      host(
        const ReferenceLink(
          reference: Reference(title: 'Ferritin', url: url),
        ),
        theme,
        opened,
      ),
    );
    expect(find.text('From WikiMed: Ferritin'), findsOneWidget);
    await tester.tap(find.text('From WikiMed: Ferritin'));
    await tester.pump();
    expect(opened, [Uri.parse(url)]);
  });

  testBothThemes('without an address the title shows as text', (
    tester,
    theme,
  ) async {
    final opened = <Uri>[];
    await tester.pumpWidget(
      host(
        const ReferenceLink(
          reference: Reference(title: 'Ferritin'),
          learnMore: true,
        ),
        theme,
        opened,
      ),
    );
    expect(find.text('Learn more: Ferritin'), findsOneWidget);
    expect(find.byType(InkWell), findsNothing);
  });

  testWidgets('an insight card shows its Learn more line', (tester) async {
    await usePhoneSize(tester);
    final insight = Insight.fromJson({
      ...Fixtures.insight(severity: 'watch'),
      'learnMore': {
        'source': 'WikiMed',
        'title': 'Sleep deprivation',
        'url': url,
      },
    });
    await tester.pumpWidget(
      host(InsightCard(insight: insight, animateIn: false), ThemeData(), []),
    );
    expect(find.text('Learn more: Sleep deprivation'), findsOneWidget);
  });
}
