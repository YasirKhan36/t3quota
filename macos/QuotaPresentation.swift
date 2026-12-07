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
    let status: ProviderStatus?
    let now: Date
    let monochrome: Bool
    @Environment(\.colorScheme) private var colorScheme

    private var cardFill: Color {
        Color.primary.opacity(colorScheme == .dark ? 0.045 : 0.032)
    }

    private var cardStroke: Color {
        Color.primary.opacity(colorScheme == .dark ? 0.095 : 0.085)
    }

    private var snapshot: Snapshot? { status?.snapshot }
    private var isStale: Bool { snapshot.map { Staleness.isStale($0, at: now) } ?? false }

    /// What to say under the limits, in priority order: a failed check, then old numbers.
    private var note: (symbol: String, text: String)? {
        if let problem = status?.problem {
            let suffix: String
            switch (snapshot, status?.source) {
            case (nil, _): suffix = ""
            case (_, .t3Cache?): suffix = " Showing T3 Code’s numbers instead."
            default: suffix = " Showing the last numbers t3quota saw."
            }
            return ("exclamationmark.circle", problem + suffix)
        }
        guard isStale else { return nil }
        let text = status?.source == .t3Cache
            ? "T3 Code hasn’t updated these numbers recently. Open T3 Code to refresh them."
            : "These numbers may be out of date. Try refreshing."
        return ("clock", text)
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
                if status?.isLoading == true && snapshot != nil {
                    ProgressView()
                        .controlSize(.mini)
                        .accessibilityLabel("Checking quota")
                }
                if let snapshot {
                    HStack(spacing: 3) {
                        if isStale {
                            Image(systemName: "clock")
                                .accessibilityHidden(true)
                        }
                        Text(Staleness.ageLabel(since: snapshot.checked, at: now))
                            .monospacedDigit()
                    }
                    .font(.caption2)
                    .foregroundStyle(isStale && !monochrome ? AnyShapeStyle(Color.orange) : AnyShapeStyle(.secondary))
                    .lineLimit(1)
                    .truncationMode(.tail)
                    .help("\(status?.source?.description ?? "Checked") at \(snapshot.checked.formatted(date: .abbreviated, time: .standard))")
                }
            }

            if let snapshot {
                VStack(alignment: .leading, spacing: 9) {
                    ForEach(snapshot.limits) { limit in
                        QuotaLimitRow(limit: limit, now: now, monochrome: monochrome)
                    }
                }
                .opacity(isStale ? 0.6 : 1)
            }

            if let note {
                HStack(alignment: .firstTextBaseline, spacing: 6) {
                    Image(systemName: note.symbol)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .frame(width: 14, alignment: .center)
                        .accessibilityHidden(true)
                    Text(note.text)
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
}

private struct QuotaLimitRow: View {
    let limit: Limit
    let now: Date
    let monochrome: Bool
    @Environment(\.colorScheme) private var colorScheme

    private var remaining: Double { limit.remaining(at: now) }
    private var isLow: Bool { remaining < QuotaLayout.lowQuotaThreshold }
    private var fraction: Double { max(0, min(1, remaining / 100)) }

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
                    Text(remaining / 100, format: .percent.precision(.fractionLength(0...1)))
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
            Text(limit.resetLabel(at: now))
                .font(.caption2)
                .foregroundStyle(.secondary)
                .lineLimit(1)
        }
        .accessibilityElement(children: .combine)
    }
}

/// The collapsed dashboard: one line per provider, no bars. Up to three windows show inline as
/// "5h 77%"; the full labels and reset times are in the tooltip.
struct QuotaCompactList: View {
    let providers: [Provider]
    let statuses: [Provider: ProviderStatus]
    let now: Date
    let monochrome: Bool
    @Environment(\.colorScheme) private var colorScheme

    private var cardFill: Color { Color.primary.opacity(colorScheme == .dark ? 0.045 : 0.032) }
    private var cardStroke: Color { Color.primary.opacity(colorScheme == .dark ? 0.095 : 0.085) }

    var body: some View {
        VStack(spacing: 0) {
            ForEach(Array(providers.enumerated()), id: \.element.id) { index, provider in
                QuotaCompactRow(provider: provider, status: statuses[provider], now: now, monochrome: monochrome)
                if index < providers.count - 1 {
                    Divider().padding(.leading, 26)
                }
            }
        }
        .background(cardFill, in: RoundedRectangle(cornerRadius: QuotaLayout.cardRadius, style: .continuous))
        .overlay {
            RoundedRectangle(cornerRadius: QuotaLayout.cardRadius, style: .continuous)
                .strokeBorder(cardStroke)
                .allowsHitTesting(false)
        }
    }
}

private struct QuotaCompactRow: View {
    let provider: Provider
    let status: ProviderStatus?
    let now: Date
    let monochrome: Bool
    @Environment(\.colorScheme) private var colorScheme

    private static let maxInline = 3
    private var snapshot: Snapshot? { status?.snapshot }
    private var isStale: Bool { snapshot.map { Staleness.isStale($0, at: now) } ?? false }

    private var tooltip: String {
        var lines: [String] = []
        if let snapshot {
            for limit in snapshot.limits {
                let percent = (limit.remaining(at: now) / 100).formatted(.percent.precision(.fractionLength(0...1)))
                lines.append("\(limit.label): \(percent) left · \(limit.resetLabel(at: now))")
            }
            lines.append("\(Staleness.ageLabel(since: snapshot.checked, at: now)) · \(status?.source?.description ?? "")")
        }
        if let problem = status?.problem { lines.append(problem) }
        return lines.joined(separator: "\n")
    }

    var body: some View {
        HStack(spacing: 8) {
            Circle()
                .fill(provider.indicatorColor(monochrome: monochrome, colorScheme: colorScheme))
                .frame(width: QuotaLayout.dotSize, height: QuotaLayout.dotSize)
                .accessibilityHidden(true)
            Text(provider.rawValue)
                .font(.subheadline.weight(.semibold))
                .lineLimit(1)
                .frame(width: 78, alignment: .leading)

            if let snapshot {
                HStack(spacing: 10) {
                    ForEach(snapshot.limits.prefix(Self.maxInline)) { limit in
                        chip(limit)
                    }
                }
                .opacity(isStale ? 0.6 : 1)
                Spacer(minLength: 4)
                if status?.isLoading == true {
                    ProgressView().controlSize(.mini)
                } else if isStale || status?.problem != nil {
                    Image(systemName: status?.problem != nil ? "exclamationmark.circle" : "clock")
                        .font(.caption)
                        .foregroundStyle(isStale && !monochrome ? AnyShapeStyle(Color.orange) : AnyShapeStyle(.secondary))
                        .accessibilityLabel(status?.problem ?? "Numbers may be out of date")
                }
            } else if let problem = status?.problem {
                Text(problem)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .truncationMode(.tail)
                Spacer(minLength: 0)
            } else {
                Text("Checking…")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                Spacer(minLength: 0)
                ProgressView().controlSize(.mini)
            }
        }
        .padding(.horizontal, QuotaLayout.cardPadding)
        .padding(.vertical, 9)
        .contentShape(Rectangle())
        .help(tooltip)
        .accessibilityElement(children: .combine)
        .accessibilityHint(tooltip)
    }

    private func chip(_ limit: Limit) -> some View {
        let remaining = limit.remaining(at: now)
        let isLow = remaining < QuotaLayout.lowQuotaThreshold
        return HStack(alignment: .firstTextBaseline, spacing: 3) {
            Text(limit.shortLabel)
                .font(.caption2)
                .foregroundStyle(.secondary)
            Text(remaining / 100, format: .percent.precision(.fractionLength(0)))
                .font(.caption.weight(.semibold).monospacedDigit())
                .foregroundStyle(isLow && !monochrome ? AnyShapeStyle(Color.orange) : AnyShapeStyle(.primary))
        }
        .fixedSize()
    }
}
