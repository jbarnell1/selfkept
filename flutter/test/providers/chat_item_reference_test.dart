import 'package:flutter_test/flutter_test.dart';
import 'package:selfkept/models/assistant.dart';
import 'package:selfkept/models/reference.dart';
import 'package:selfkept/providers/assistant_chat_session.dart';

void main() {
  const url =
      'https://box.example.ts.net:10112/content/mdwiki_en_all_maxi_2025-11/Ferritin';

  test('a reply with a source drops the source block the server added', () {
    final item = ChatItem(
      key: 'r1',
      role: MessageRole.assistant,
      text: 'Ferritin stores iron.\n\nFrom WikiMed: Ferritin\n$url',
      reference: const Reference(title: 'Ferritin', url: url),
    );
    expect(item.replyText, 'Ferritin stores iron.');
  });

  test('a reply without a source keeps every word', () {
    final item = ChatItem(
      key: 'r2',
      role: MessageRole.assistant,
      text: 'You slept well.\n\nFrom WikiMed: Ferritin',
    );
    expect(item.replyText, 'You slept well.\n\nFrom WikiMed: Ferritin');
  });

  test('a stored reply carries its reference into the chat item', () {
    final item = ChatItem.fromMessage(
      AssistantMessage.fromJson({
        'id': 'm1',
        'role': 'assistant',
        'content': 'Ferritin stores iron.\n\nFrom WikiMed: Ferritin\n$url',
        'reference': {'source': 'WikiMed', 'title': 'Ferritin', 'url': url},
      }),
    );
    expect(item.replyText, 'Ferritin stores iron.');
    expect(item.reference?.link, Uri.parse(url));
  });
}
