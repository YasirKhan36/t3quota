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

/// Colors shared by the bar and ring gauges: neutral, or orange once quota runs low.
enum QuotaGauge {
    static func track(_ colorScheme: ColorScheme) -> Color {
        Color.primary.opacity(colorScheme == .dark ? 0.13 : 0.095)
    }

    static func fill(isLow: Bool, monochrome: Bool, _ colorScheme: ColorScheme) -> Color {
        if isLow && !monochrome { return .orange }
        return Color.primary.opacity(colorScheme == .dark ? 0.64 : 0.58)
    }

    /// A ring is thinner and shorter than a bar, so it needs more contrast to read as progress.
    static func ringTrack(_ colorScheme: ColorScheme) -> Color {
        Color.primary.opacity(colorScheme == .dark ? 0.16 : 0.12)
    }

    static func ringFill(isLow: Bool, monochrome: Bool, _ colorScheme: ColorScheme) -> Color {
        if isLow && !monochrome { return .orange }
        return Color.primary.opacity(colorScheme == .dark ? 0.85 : 0.78)
    }
}

extension QuotaViewMode: Identifiable {
    var id: String { rawValue }

    var title: String {
        switch self {
        case .cards: return "Cards"
        case .dashboard: return "Dashboard"
        case .compact: return "Compact"
        }
    }

    var symbolName: String {
        switch self {
        case .cards: return "rectangle.grid.1x2"
        case .dashboard: return "square.grid.2x2"
        case .compact: return "list.bullet"
        }
    }
}

/// The rounded, faintly filled panel that cards, tiles, and settings groups sit on.
private struct QuotaCardChrome: ViewModifier {
    @Environment(\.colorScheme) private var colorScheme

    func body(content: Content) -> some View {
        let shape = RoundedRectangle(cornerRadius: QuotaLayout.cardRadius, style: .continuous)
        content
            .background(Color.primary.opacity(colorScheme == .dark ? 0.045 : 0.032), in: shape)
            .overlay {
                shape
                    .strokeBorder(Color.primary.opacity(colorScheme == .dark ? 0.095 : 0.085))
                    .allowsHitTesting(false)
            }
    }
}

extension View {
    func quotaCardChrome() -> some View { modifier(QuotaCardChrome()) }
}

/// Three icon segments for the popover layouts. The selected one sits on a raised pill.
struct QuotaViewModePicker: View {
    let selection: QuotaViewMode
    let select: (QuotaViewMode) -> Void
    @State private var hovered: QuotaViewMode?

    var body: some View {
        HStack(spacing: 2) {
            ForEach(QuotaViewMode.allCases) { mode in
                let isSelected = mode == selection
                Button { select(mode) } label: {
                    Image(systemName: mode.symbolName)
                        .font(.system(size: 11.5, weight: .medium))
                        .foregroundStyle(Color.primary.opacity(isSelected || hovered == mode ? 1 : 0.6))
                        .frame(width: 26, height: 22)
                        .background(
                            RoundedRectangle(cornerRadius: 5, style: .continuous)
                                .fill(Color.primary.opacity(isSelected ? 0.12 : hovered == mode ? 0.06 : 0))
                        )
                        .contentShape(RoundedRectangle(cornerRadius: 5, style: .continuous))
                }
                .buttonStyle(.borderless)
                .onHover { hovered = $0 ? mode : (hovered == mode ? nil : hovered) }
                .help("\(mode.title) view")
                .accessibilityLabel("\(mode.title) view")
                .accessibilityAddTraits(isSelected ? .isSelected : [])
            }
        }
        .padding(2)
        .background(Color.primary.opacity(0.05), in: RoundedRectangle(cornerRadius: 7, style: .continuous))
        .onDisappear { hovered = nil }
    }
}

struct QuotaSettingsSection<Content: View>: View {
    let title: String
    @ViewBuilder let content: Content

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
            .quotaCardChrome()
        }
    }
}

struct QuotaProviderCard: View {
    let provider: Provider
    let status: ProviderStatus?
    let now: Date
    let monochrome: Bool
    @Environment(\.colorScheme) private var colorScheme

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
        .quotaCardChrome()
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
                    Capsule().fill(QuotaGauge.track(colorScheme))
                    if fraction > 0 {
                        Capsule()
                            .fill(QuotaGauge.fill(isLow: isLow, monochrome: monochrome, colorScheme))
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

/// The compact view: one line per provider, no bars. Up to three windows show inline as
/// "5h 77%"; the full labels and reset times are in the tooltip.
struct QuotaCompactList: View {
    let providers: [Provider]
    let statuses: [Provider: ProviderStatus]
    let now: Date
    let monochrome: Bool

    var body: some View {
        VStack(spacing: 0) {
            ForEach(Array(providers.enumerated()), id: \.element.id) { index, provider in
                QuotaCompactRow(provider: provider, status: statuses[provider], now: now, monochrome: monochrome)
                if index < providers.count - 1 {
                    Divider().padding(.leading, 26)
                }
            }
        }
        .clipShape(RoundedRectangle(cornerRadius: QuotaLayout.cardRadius, style: .continuous))
        .quotaCardChrome()
    }
}

private struct QuotaCompactRow: View {
    let provider: Provider
    let status: ProviderStatus?
    let now: Date
    let monochrome: Bool
    @State private var isHovered = false
    @Environment(\.colorScheme) private var colorScheme

    private static let maxInline = 3
    private var snapshot: Snapshot? { status?.snapshot }
    private var isStale: Bool { snapshot.map { Staleness.isStale($0, at: now) } ?? false }

    private var tooltip: String {
        var lines: [String] = []
        if let snapshot {
            for limit in snapshot.limits {
                let percent = (limit.remaining(at: now) / 100).formatted(.percent.precision(.fractionLength(0...1)))
                lines.append("\(limit.name) · \(percent) · \(limit.resetLabel(at: now))")
            }
            let age = Staleness.ageLabel(since: snapshot.checked, at: now)
            if let source = status?.source?.shortName {
                lines.append("\(age) (\(source))")
            } else {
                lines.append(age)
            }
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
                .layoutPriority(1)
            if status?.isLoading == true {
                ProgressView().controlSize(.mini)
            } else if snapshot != nil && (isStale || status?.problem != nil) {
                Image(systemName: status?.problem != nil ? "exclamationmark.circle" : "clock")
                    .font(.caption)
                    .foregroundStyle(isStale && !monochrome ? AnyShapeStyle(Color.orange) : AnyShapeStyle(.secondary))
                    .accessibilityLabel(status?.problem ?? "Numbers may be out of date")
            }
            Spacer(minLength: 8)

            if let snapshot {
                HStack(spacing: 8) {
                    ForEach(snapshot.limits.prefix(Self.maxInline)) { limit in
                        chip(limit)
                    }
                }
                .opacity(isStale ? 0.6 : 1)
            } else {
                Text(status?.problem ?? "Checking…")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .truncationMode(.tail)
            }
        }
        .padding(.horizontal, QuotaLayout.cardPadding)
        .padding(.vertical, 9)
        .background(Color.primary.opacity(isHovered ? (colorScheme == .dark ? 0.04 : 0.03) : 0))
        .contentShape(Rectangle())
        .onHover { isHovered = $0 }
        .onDisappear { isHovered = false }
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
                .frame(minWidth: 34, alignment: .trailing)
        }
        .fixedSize()
    }
}

/// Tile geometry for the dashboard. Uses roomy 88×88 squares by default (1–2 limits per provider)
/// and steps down uniformly to 73×80 tiles when any visible provider has three or more limits so
/// every tile shows its reset time clearly beside the longest provider names without truncation.
private struct DashboardTileMetrics {
    let width: CGFloat
    let height: CGFloat
    let ringDiameter: CGFloat
    let ringStroke: CGFloat
    let tileSpacing: CGFloat
    let labelFontSize: CGFloat
    let resetFontSize: CGFloat

    static let standard = Self(width: 88, height: 88, ringDiameter: 48, ringStroke: 3.5, tileSpacing: 8, labelFontSize: 10.5, resetFontSize: 8.5)
    static let dense = Self(width: 73, height: 80, ringDiameter: 44, ringStroke: 3.25, tileSpacing: 4, labelFontSize: 9.5, resetFontSize: 7.5)
}

/// The dashboard: one horizontal strip per provider, separated by hairline dividers, with uniform
/// ring-gauge tiles (showing percent, window name, and reset countdown) aligned on the right.
/// Every provider keeps its own freshness on the left—omitted while fresh.
struct QuotaDashboardGrid: View {
    let providers: [Provider]
    let statuses: [Provider: ProviderStatus]
    let now: Date
    let monochrome: Bool
    @Environment(\.colorScheme) private var colorScheme

    private var metrics: DashboardTileMetrics {
        let hasThreeOrMore = providers.contains { (statuses[$0]?.snapshot?.limits.count ?? 0) >= 3 }
        return hasThreeOrMore ? .dense : .standard
    }

    var body: some View {
        let tileMetrics = metrics
        VStack(spacing: 0) {
            ForEach(Array(providers.enumerated()), id: \.element.id) { index, provider in
                QuotaDashboardRow(
                    provider: provider,
                    status: statuses[provider],
                    now: now,
                    monochrome: monochrome,
                    metrics: tileMetrics
                )
                if index < providers.count - 1 {
                    Divider()
                        .opacity(colorScheme == .dark ? 0.55 : 0.7)
                        .padding(.vertical, 8)
                }
            }
        }
    }
}

private struct QuotaDashboardRow: View {
    let provider: Provider
    let status: ProviderStatus?
    let now: Date
    let monochrome: Bool
    let metrics: DashboardTileMetrics
    @Environment(\.colorScheme) private var colorScheme

    private static let maxTilesPerRow = 3
    private var snapshot: Snapshot? { status?.snapshot }
    private var limits: [Limit] { snapshot?.limits ?? [] }
    private var isStale: Bool { snapshot.map { Staleness.isStale($0, at: now) } ?? false }
    private var ageText: String? { snapshot.flatMap { Staleness.shortAgeLabel(since: $0.checked, at: now) } }

    /// Full check details for hover: a fallback problem if present, plus the exact age and source.
    private var headerTooltip: String {
        var lines: [String] = []
        if let problem = status?.problem {
            if snapshot != nil {
                let fallback = status?.source == .t3Cache
                    ? "Showing T3 Code’s numbers instead."
                    : "Showing the last numbers t3quota saw."
                lines.append("\(problem) \(fallback)")
            } else {
                lines.append(problem)
            }
        }
        if let snapshot {
            let age = Staleness.ageLabel(since: snapshot.checked, at: now)
            if let source = status?.source?.shortName {
                lines.append("\(age) (\(source))")
            } else {
                lines.append(age)
            }
        }
        return lines.joined(separator: "\n")
    }

    var body: some View {
        let hasMeta = snapshot != nil && (isStale || ageText != nil || status?.problem != nil || status?.isLoading == true)

        HStack(alignment: .center, spacing: 6) {
            VStack(alignment: .leading, spacing: 3) {
                HStack(spacing: 6) {
                    Circle()
                        .fill(provider.indicatorColor(monochrome: monochrome, colorScheme: colorScheme))
                        .frame(width: QuotaLayout.dotSize, height: QuotaLayout.dotSize)
                        .accessibilityHidden(true)
                    Text(provider.rawValue)
                        .font(.system(size: 12.5, weight: .semibold))
                        .lineLimit(1)
                        .layoutPriority(1)
                        .accessibilityAddTraits(.isHeader)
                }

                if hasMeta {
                    HStack(spacing: 3.5) {
                        if status?.isLoading == true && snapshot != nil {
                            ProgressView()
                                .controlSize(.mini)
                                .scaleEffect(0.65)
                                .accessibilityLabel("Checking quota")
                        }
                        if snapshot != nil && status?.problem != nil {
                            Image(systemName: "exclamationmark.circle")
                                .font(.system(size: 9.5))
                                .foregroundStyle(.secondary)
                                .accessibilityHidden(true)
                        }
                        if isStale {
                            Image(systemName: "clock")
                                .font(.system(size: 9))
                                .foregroundStyle(monochrome ? AnyShapeStyle(.secondary) : AnyShapeStyle(Color.orange))
                                .accessibilityHidden(true)
                        }
                        if let ageText {
                            Text(ageText)
                                .font(.system(size: 10, weight: .medium).monospacedDigit())
                                .foregroundStyle(isStale && !monochrome ? AnyShapeStyle(Color.orange) : AnyShapeStyle(.secondary))
                        }
                    }
                    .padding(.leading, 12)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .contentShape(Rectangle())
            .help(headerTooltip)

            if !limits.isEmpty {
                let tileRows = stride(from: 0, to: limits.count, by: Self.maxTilesPerRow).map {
                    Array(limits[$0..<min($0 + Self.maxTilesPerRow, limits.count)])
                }
                VStack(alignment: .trailing, spacing: metrics.tileSpacing) {
                    ForEach(Array(tileRows.enumerated()), id: \.offset) { _, rowLimits in
                        HStack(spacing: metrics.tileSpacing) {
                            ForEach(rowLimits) { limit in
                                QuotaDashboardTile(
                                    limit: limit,
                                    now: now,
                                    monochrome: monochrome,
                                    metrics: metrics
                                )
                            }
                        }
                    }
                }
                .opacity(isStale ? 0.6 : 1)
            } else if let problem = status?.problem {
                Text(problem)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .lineLimit(2)
                    .multilineTextAlignment(.trailing)
                    .padding(.vertical, 4)
                    .help(problem)
            } else {
                HStack(spacing: 5) {
                    ProgressView().controlSize(.mini)
                    Text("Checking…")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
                .padding(.vertical, 4)
            }
        }
    }
}

private struct QuotaDashboardTile: View {
    let limit: Limit
    let now: Date
    let monochrome: Bool
    let metrics: DashboardTileMetrics
    @State private var isHovered = false
    @Environment(\.colorScheme) private var colorScheme

    private var remaining: Double { limit.remaining(at: now) }
    private var isLow: Bool { remaining < QuotaLayout.lowQuotaThreshold }
    private var fraction: Double { max(0, min(1, remaining / 100)) }
    private var wholePercent: Int { Int(max(0, min(100, remaining)).rounded()) }

    /// Three-digit "100%" steps down slightly so it keeps clean breathing room inside the ring.
    private var percentFontSize: CGFloat {
        metrics.ringDiameter * (wholePercent >= 100 ? 0.225 : 0.255)
    }

    var body: some View {
        let shortReset = limit.shortResetLabel(at: now)
        VStack(spacing: 0) {
            ZStack {
                Circle()
                    .inset(by: metrics.ringStroke / 2)
                    .stroke(QuotaGauge.ringTrack(colorScheme), lineWidth: metrics.ringStroke)
                if fraction >= 1 {
                    // Draw a closed circle at 100% so round caps never overlap and brighten at 12 o'clock.
                    Circle()
                        .inset(by: metrics.ringStroke / 2)
                        .stroke(
                            QuotaGauge.ringFill(isLow: isLow, monochrome: monochrome, colorScheme),
                            lineWidth: metrics.ringStroke
                        )
                } else if fraction > 0 {
                    Circle()
                        .inset(by: metrics.ringStroke / 2)
                        .trim(from: 0, to: fraction)
                        .stroke(
                            QuotaGauge.ringFill(isLow: isLow, monochrome: monochrome, colorScheme),
                            style: StrokeStyle(lineWidth: metrics.ringStroke, lineCap: .round)
                        )
                        .rotationEffect(.degrees(-90))
                        .animation(.snappy(duration: 0.22), value: fraction)
                }
                Text("\(wholePercent)%")
                    .font(.system(size: percentFontSize, weight: .semibold, design: .rounded))
                    .tracking(-0.3)
            }
            .frame(width: metrics.ringDiameter, height: metrics.ringDiameter)

            Spacer().frame(height: 4)

            HStack(spacing: 2.5) {
                if isLow {
                    Image(systemName: "exclamationmark.circle.fill")
                        .font(.system(size: 8))
                        .foregroundStyle(monochrome ? Color.secondary : Color.orange)
                }
                Text(limit.name)
                    .font(.system(size: metrics.labelFontSize, weight: .medium))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .truncationMode(.tail)
            }
            .padding(.horizontal, 4)

            Text(shortReset)
                .font(.system(size: metrics.resetFontSize, weight: .regular))
                .foregroundStyle(.secondary)
                .lineLimit(1)
                .minimumScaleFactor(0.9)
                .truncationMode(.tail)
                .padding(.horizontal, 2)
                .padding(.top, 1)
        }
        .frame(width: metrics.width, height: metrics.height)
        .quotaCardChrome()
        .overlay {
            if isHovered {
                RoundedRectangle(cornerRadius: QuotaLayout.cardRadius, style: .continuous)
                    .fill(Color.primary.opacity(colorScheme == .dark ? 0.035 : 0.025))
                    .allowsHitTesting(false)
            }
        }
        .contentShape(RoundedRectangle(cornerRadius: QuotaLayout.cardRadius, style: .continuous))
        .onHover { isHovered = $0 }
        .onDisappear { isHovered = false }
        .help("\(limit.name) · \(wholePercent)% · \(limit.resetLabel(at: now))")
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("\(limit.label), \(wholePercent) percent left\(isLow ? ", low" : ""), \(limit.resetLabel(at: now))")
    }
}
