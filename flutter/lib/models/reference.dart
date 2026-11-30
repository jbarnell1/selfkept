import '../utils/json_reader.dart';

/// An article in a reference library the household runs itself, such as
/// WikiMed, that the server chose for a reply or a card. [url] is empty when
/// the owner set no address phones can open; the title then shows alone.
class Reference {
  final String source;
  final String title;
  final String url;

  const Reference({
    this.source = 'WikiMed',
    required this.title,
    this.url = '',
  });

  /// Only a real http or https address is offered as a link.
  Uri? get link {
    final uri = Uri.tryParse(url.trim());
    if (uri == null || uri.host.isEmpty) return null;
    if (uri.scheme != 'https' && uri.scheme != 'http') return null;
    return uri;
  }

  /// Null for a missing object or one without a title.
  static Reference? maybe(Map<String, dynamic>? json) {
    if (json == null) return null;
    final r = JsonReader(json);
    final title = r.string('title').trim();
    if (title.isEmpty) return null;
    final source = r.string('source').trim();
    return Reference(
      source: source.isEmpty ? 'WikiMed' : source,
      title: title,
      url: r.string('url'),
    );
  }
}
