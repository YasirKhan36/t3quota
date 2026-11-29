import SwiftUI

enum QuotaLayout {
    static let popoverWidth: CGFloat = 342
    static let popoverMaxListHeight: CGFloat = 500
    static let inset: CGFloat = 14
    static let cardRadius: CGFloat = 11
    static let cardPadding: CGFloat = 12
    static let cardSpacing: CGFloat = 8
    static let controlSize: CGFloat = 28
    static let iconSize: CGFloat = 13
    static let dotSize: CGFloat = 6
    static let lowQuotaThreshold: Double = 15
}

extension Provider {
    var tint: Color {
        switch self {
        case .codex: return .mint
        case .claude: return .orange
        case .gemini: return .blue
        case .cursor: return .purple
        case .grok: return .teal
        case .openCode: return .indigo
        case .muse: return .pink
        }
    }

    func indicatorColor(monochrome: Bool, colorScheme: ColorScheme) -> Color {
        guard monochrome else { return tint }
        return Color.primary.opacity(colorScheme == .dark ? 0.54 : 0.44)
    }
}

struct QuotaIconButtonChrome: ViewModifier {
    let isHovered: Bool
    let isDisabled: Bool

    private var iconOpacity: Double {
        if isDisabled { return 0.35 }
        return isHovered ? 1.0 : 0.72
    }

    func body(content: Content) -> some View {
        content
            .font(.system(size: QuotaLayout.iconSize, weight: .medium))
            .foregroundStyle(Color.primary.opacity(iconOpacity))
            .frame(width: QuotaLayout.controlSize, height: QuotaLayout.controlSize)
            .background(
                RoundedRectangle(cornerRadius: 7, style: .continuous)
                    .fill(Color.primary.opacity(isHovered && !isDisabled ? 0.08 : 0))
            )
            .contentShape(RoundedRectangle(cornerRadius: 7, style: .continuous))
    }
}

struct QuotaSettingsSection<Content: View>: View {
    let title: String
    @ViewBuilder let content: Content
    @Environment(\.colorScheme) private var colorScheme

    private var cardFill: Color {
        Color.primary.opacity(colorScheme == .dark ? 0.045 : 0.032)
    }

    private var cardStroke: Color {
        Color.primary.opacity(colorScheme == .dark ? 0.095 : 0.085)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(title)
                .font(.caption.weight(.semibold))
                .foregroundStyle(.secondary)
                .padding(.leading, 2)
                .accessibilityAddTraits(.isHeader)

            VStack(alignment: .leading, spacing: 0) {
                content
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(cardFill, in: RoundedRectangle(cornerRadius: QuotaLayout.cardRadius, style: .continuous))
            .overlay {
                RoundedRectangle(cornerRadius: QuotaLayout.cardRadius, style: .continuous)
                    .strokeBorder(cardStroke)
                    .allowsHitTesting(false)
            }
        }
    }
}

struct QuotaProviderCard: View {
    let provider: Provider
    let snapshot: Snapshot?
    let error: String?
    let monochrome: Bool
    @Environment(\.colorScheme) private var colorScheme

    private var cardFill: Color {
        Color.primary.opacity(colorScheme == .dark ? 0.045 : 0.032)
    }

    private var cardStroke: Color {
        Color.primary.opacity(colorScheme == .dark ? 0.095 : 0.085)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack(alignment: .center, spacing: 7) {
                Circle()
                    .fill(provider.indicatorColor(monochrome: monochrome, colorScheme: colorScheme))
                    .frame(width: QuotaLayout.dotSize, height: QuotaLayout.dotSize)
                    .accessibilityHidden(true)
                Text(provider.rawValue)
                    .font(.subheadline.weight(.semibold))
                    .lineLimit(1)
                    .layoutPriority(1)
                    .accessibilityAddTraits(.isHeader)
                Spacer(minLength: 8)
                if let snapshot {
                    Text(checkedLabel(for: snapshot.checked))
                        .font(.caption2.monospacedDigit())
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                        .truncationMode(.tail)
                }
            }

            if let snapshot {
                VStack(alignment: .leading, spacing: 9) {
                    ForEach(snapshot.limits) { limit in
                        QuotaLimitRow(limit: limit, monochrome: monochrome)
                    }
                }
            }

            if let error {
                HStack(alignment: .firstTextBaseline, spacing: 6) {
                    Image(systemName: "exclamationmark.circle")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .frame(width: 14, alignment: .center)
                        .accessibilityHidden(true)
                    Text(error)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
            } else if snapshot == nil {
                HStack(alignment: .center, spacing: 6) {
                    ProgressView()
                        .controlSize(.mini)
                        .frame(width: 14, height: 14, alignment: .center)
                    Text("Checking quota…")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
            }
        }
        .padding(QuotaLayout.cardPadding)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(cardFill, in: RoundedRectangle(cornerRadius: QuotaLayout.cardRadius, style: .continuous))
        .overlay {
            RoundedRectangle(cornerRadius: QuotaLayout.cardRadius, style: .continuous)
                .strokeBorder(cardStroke)
                .allowsHitTesting(false)
        }
    }

    private func checkedLabel(for date: Date) -> String {
        let formatted = date.formatted(
            date: Calendar.current.isDateInToday(date) ? .omitted : .abbreviated,
            time: .shortened
        )
        return "Checked \(formatted)"
    }
}

private struct QuotaLimitRow: View {
    let limit: Limit
    let monochrome: Bool
    @Environment(\.colorScheme) private var colorScheme

    private var isLow: Bool { limit.remaining < QuotaLayout.lowQuotaThreshold }
    private var fraction: Double { max(0, min(1, limit.remaining / 100)) }

    private var trackColor: Color {
        Color.primary.opacity(colorScheme == .dark ? 0.13 : 0.095)
    }

    private var fillColor: Color {
        if isLow && !monochrome { return .orange }
        return Color.primary.opacity(colorScheme == .dark ? 0.64 : 0.58)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack(alignment: .firstTextBaseline, spacing: 6) {
                Text(limit.label)
                    .font(.caption)
                    .lineLimit(1)
                    .truncationMode(.tail)
                Spacer(minLength: 8)
                HStack(alignment: .firstTextBaseline, spacing: 4) {
                    if isLow {
                        Image(systemName: "exclamationmark.circle.fill")
                            .font(.caption2)
                            .foregroundStyle(monochrome ? Color.secondary : Color.orange)
                            .accessibilityLabel("Low quota")
                    }
                    Text(limit.remaining / 100, format: .percent.precision(.fractionLength(0...1)))
                        .font(.caption.weight(.semibold).monospacedDigit())
                }
            }
            GeometryReader { geometry in
                ZStack(alignment: .leading) {
                    Capsule().fill(trackColor)
                    if fraction > 0 {
                        Capsule()
                            .fill(fillColor)
                            .frame(width: min(geometry.size.width, max(5, geometry.size.width * fraction)))
                    }
                }
                .animation(.snappy(duration: 0.22), value: fraction)
            }
            .frame(height: 5)
            .accessibilityHidden(true)
            Text(limit.resetLabel)
                .font(.caption2)
                .foregroundStyle(.secondary)
                .lineLimit(1)
        }
        .accessibilityElement(children: .combine)
    }
}
