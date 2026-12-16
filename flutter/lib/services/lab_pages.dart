import 'dart:math' as math;
import 'dart:ui' as ui;

import 'package:flutter/foundation.dart';
import 'package:image_picker/image_picker.dart';

/// Where result pages come from.
enum LabPageSource { camera, gallery }

/// Picks the pages of a results report and joins them into the one image a
/// panel keeps. A seam so tests hand over bytes without the platform picker.
abstract class LabPagePicker {
  const LabPagePicker();

  /// The most pages read for one panel.
  static const int maxPages = 10;

  /// The camera gives one page, the gallery up to [maxPages]. Empty when the
  /// person backed out or the picker failed.
  Future<List<Uint8List>> pick(LabPageSource source);

  /// One image holding every page, top to bottom, for the panel's record.
  /// Null when there are no pages.
  Future<Uint8List?> combine(List<Uint8List> pages);
}

/// The phone's own camera and photo picker, through image_picker.
class ImageLabPagePicker extends LabPagePicker {
  const ImageLabPagePicker();

  static const double _maxSide = 2000;
  static const int _quality = 85;

  @override
  Future<List<Uint8List>> pick(LabPageSource source) async {
    try {
      final List<XFile> files;
      if (source == LabPageSource.camera) {
        final file = await ImagePicker().pickImage(
          source: ImageSource.camera,
          maxWidth: _maxSide,
          imageQuality: _quality,
        );
        files = file == null ? const [] : [file];
      } else {
        files = await ImagePicker().pickMultiImage(
          maxWidth: _maxSide,
          imageQuality: _quality,
          limit: LabPagePicker.maxPages,
        );
      }
      return [
        for (final file in files.take(LabPagePicker.maxPages))
          await file.readAsBytes(),
      ];
    } catch (e) {
      debugPrint('The photo picker did not open: $e');
      return const [];
    }
  }

  @override
  Future<Uint8List?> combine(List<Uint8List> pages) => stitchPages(pages);
}

/// The server keeps one image per panel, at most 8 MB; this leaves room.
const int maxStitchedBytes = 7 * 1024 * 1024;

/// Tall enough for ten phone screenshots, short enough for any phone's GPU.
const int _maxStitchedHeight = 8192;
const int _maxStitchedWidth = 1400;
const int _minStitchedWidth = 300;

/// Every page scaled to one width and stacked top to bottom as a PNG. One
/// page comes back as it is. When the pages cannot be joined under
/// [maxStitchedBytes], the first page is kept on its own.
Future<Uint8List?> stitchPages(List<Uint8List> pages) async {
  if (pages.isEmpty) return null;
  if (pages.length == 1) return pages.first;
  final images = <ui.Image>[];
  try {
    for (final page in pages) {
      final codec = await ui.instantiateImageCodec(page);
      images.add((await codec.getNextFrame()).image);
      codec.dispose();
    }
    var width = math.min(
      _maxStitchedWidth,
      images.map((i) => i.width).reduce(math.max),
    );
    final narrowest = math.min(_minStitchedWidth, width);
    while (width >= narrowest) {
      final heights = [
        for (final image in images)
          math.max(1, (image.height * width / image.width).floor()),
      ];
      final total = heights.fold<int>(0, (a, b) => a + b);
      if (total > _maxStitchedHeight) {
        width = (width * _maxStitchedHeight / total).floor() - 1;
        continue;
      }
      final recorder = ui.PictureRecorder();
      final canvas = ui.Canvas(recorder);
      canvas.drawRect(
        ui.Rect.fromLTWH(0, 0, width.toDouble(), total.toDouble()),
        ui.Paint()..color = const ui.Color(0xFFFFFFFF),
      );
      final paint = ui.Paint()..filterQuality = ui.FilterQuality.medium;
      var top = 0.0;
      for (var i = 0; i < images.length; i++) {
        final image = images[i];
        canvas.drawImageRect(
          image,
          ui.Rect.fromLTWH(
            0,
            0,
            image.width.toDouble(),
            image.height.toDouble(),
          ),
          ui.Rect.fromLTWH(0, top, width.toDouble(), heights[i].toDouble()),
          paint,
        );
        top += heights[i];
      }
      final picture = recorder.endRecording();
      final joined = await picture.toImage(width, total);
      picture.dispose();
      final data = await joined.toByteData(format: ui.ImageByteFormat.png);
      joined.dispose();
      if (data != null && data.lengthInBytes <= maxStitchedBytes) {
        return data.buffer.asUint8List();
      }
      width = (width * 0.75).floor();
    }
  } catch (e) {
    debugPrint('The pages could not be joined: $e');
  } finally {
    for (final image in images) {
      image.dispose();
    }
  }
  return pages.first;
}
