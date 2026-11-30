import 'package:flutter/material.dart';

import '../models/reference.dart';
import '../theme/tokens.dart';
import '../utils/open_url.dart';

/// One quiet line under a reply or a card: "From WikiMed: Ferritin" or
/// "Learn more: Ferritin". With an address it opens the article; without one
/// the title shows as plain text.
class ReferenceLink extends StatelessWidget {
  final Reference reference;

  /// True for a card's "Learn more"; false for a reply's "From WikiMed".
  final bool learnMore;

  const ReferenceLink({
    super.key,
    required this.reference,
    this.learnMore = false,
  });

  static const String learnMoreLead = 'Learn more';

  String get label =>
      '${learnMore ? learnMoreLead : 'From ${reference.source}'}: ${reference.title}';

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final colors = AppColors.of(context);
    final link = reference.link;
    final style = theme.textTheme.bodySmall;
    if (link == null) {
      return Padding(
        padding: const EdgeInsets.only(top: Space.x2),
        child: Row(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Icon(Icons.menu_book_outlined, size: 16, color: colors.textSoft),
            const SizedBox(width: Space.x2),
            Expanded(
              child: Text(
                label,
                style: style?.copyWith(color: colors.textSoft),
              ),
            ),
          ],
        ),
      );
    }
    return Padding(
      padding: const EdgeInsets.only(top: Space.x1),
      child: Semantics(
        link: true,
        child: InkWell(
          borderRadius: Radii.controlRadius,
          onTap: () => openLink(context, link.toString()),
          child: Padding(
            padding: const EdgeInsets.symmetric(vertical: Space.x1),
            child: Row(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Icon(
                  Icons.menu_book_outlined,
                  size: 16,
                  color: theme.colorScheme.primary,
                ),
                const SizedBox(width: Space.x2),
                Expanded(
                  child: Text(
                    label,
                    style: style?.copyWith(
                      color: theme.colorScheme.primary,
                      decoration: TextDecoration.underline,
                      decorationColor: theme.colorScheme.primary,
                    ),
                  ),
                ),
              ],
            ),
          ),
        ),
      ),
    );
  }
}
