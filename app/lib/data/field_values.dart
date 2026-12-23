import 'api.dart';
import 'models.dart';

ApiError invalid(String message, [String? field]) => ApiError(422, 'invalid', message, field);

/// Checks a custom field value and returns its standard text, with the same rules as CustomFieldDefinition.Parse on the server.
String parseFieldValue(CustomField field, String input) {
  final text = input.trim();
  ApiError must(String expected) => invalid('${field.name} must be $expected.', field.name);
  if (text.length > 2000) throw invalid('${field.name} must be 2000 characters or fewer.', field.name);
  String option(String t) => field.options.firstWhere(
    (o) => o.toLowerCase() == t.toLowerCase(),
    orElse: () => throw invalid("${field.name}: '$t' is not one of the available options.", field.name),
  );
  String? number(String t) => RegExp(r'^[+-]?(\d{1,15}(\.\d*)?|\.\d+)$').hasMatch(t) ? _plain(t) : null;
  switch (field.type) {
    case 'Integer':
      final whole = RegExp(r'^[+-]?\d+$').hasMatch(text) ? int.tryParse(text) : null;
      return whole?.toString() ?? (throw must('a whole number'));
    case 'Decimal':
      return number(text) ?? (throw must('a number such as 12.5'));
    case 'Currency':
      final parts = text.split(RegExp(' +')), amount = number(parts.first);
      if (parts.length != 2 || amount == null) throw must('an amount and currency such as 12.50 AUD');
      return '$amount ${parseCurrency(parts[1], field.name)}';
    case 'Date':
      return isDate(text) ? text : throw must('a date such as 2026-12-31');
    case 'DateTime':
      final hasOffset = RegExp(r'^\d{4}-\d\d-\d\dT\d\d:\d\d(:\d\d(\.\d{1,7})?)?(Z|[+-]\d\d:\d\d)$').hasMatch(text);
      final at = hasOffset && isDate(text.substring(0, 10)) ? DateTime.tryParse(text) : null;
      if (at == null) throw must('a date and time with an offset such as 2026-12-31T09:00:00Z');
      return '${at.toUtc().toIso8601String().substring(0, 19)}Z';
    case 'Checkbox':
      final flag = text.toLowerCase();
      return flag == 'true' || flag == 'false' ? flag : throw must('true or false');
    case 'Select':
      return option(text);
    case 'MultiSelect':
      final chosen = {
        for (final t in text.split(';'))
          if (t.trim().isNotEmpty) option(t.trim()),
      };
      return chosen.isEmpty ? throw must('one or more options') : field.options.where(chosen.contains).join('; ');
    case 'Url':
      final uri = Uri.tryParse(text);
      if (uri == null || uri.host.isEmpty || !const {'http', 'https'}.contains(uri.scheme)) {
        throw must('a web address starting with https:// or http://');
      }
      return '$uri';
    default:
      return text;
  }
}

/// Removes signs and zeros that carry no meaning, working on the text so no digits are lost.
String _plain(String text) {
  final negative = text.startsWith('-');
  final parts = text.replaceFirst(RegExp('^[+-]'), '').split('.');
  final whole = parts.first.replaceFirst(RegExp(r'^0+(?=\d)'), ''),
      rest = parts.length > 1 ? parts[1].replaceFirst(RegExp(r'0+$'), '') : '';
  final value = '${whole.isEmpty ? '0' : whole}${rest.isEmpty ? '' : '.$rest'}';
  return negative && value != '0' ? '-$value' : value;
}

String parseCurrency(String? text, String field) {
  final code = (text ?? '').trim().toUpperCase();
  return RegExp(r'^[A-Z]{3}$').hasMatch(code) ? code : throw invalid('$field must be a three-letter code such as AUD.', field);
}

/// True only for real days: 2026-02-30 is refused, where DateTime alone would roll it into March.
bool isDate(String text) {
  final parsed = RegExp(r'^\d{4}-\d\d-\d\d$').hasMatch(text) ? DateTime.tryParse(text) : null;
  return parsed != null && parsed.month == int.parse(text.substring(5, 7)) && parsed.day == int.parse(text.substring(8, 10));
}
