import SwiftUI

extension ClipboardStatisticsCategory {
    var statisticsColor: Color {
        switch self {
        case .text: Color(red: 0.10, green: 0.42, blue: 0.91)
        case .image: Color(red: 0.95, green: 0.48, blue: 0.26)
        case .file: Color(red: 0.12, green: 0.62, blue: 0.55)
        case .folder: Color(red: 0.88, green: 0.64, blue: 0.16)
        case .code: Color(red: 0.53, green: 0.39, blue: 0.79)
        case .url: Color(red: 0.12, green: 0.64, blue: 0.82)
        case .email: Color(red: 0.80, green: 0.34, blue: 0.45)
        }
    }
}

struct ClipboardTrendChart: View {
    let points: [StatisticsTrendPoint]
    let isHourly: Bool
    let periodTitle: String
    let accent: Color

    @State private var hoveredDate: Date?

    private let plotHeight: CGFloat = 136
    private var barSpacing: CGFloat { points.count > 35 ? 3 : 6 }

    private var hoveredPoint: StatisticsTrendPoint? {
        points.first { $0.date == hoveredDate }
    }

    private var axisMaximum: Int {
        Self.axisMaximum(for: points.map(\.count).max() ?? 0)
    }

    static func axisMaximum(for value: Int) -> Int {
        guard value > 1 else { return 1 }
        var magnitude = 1
        while value > magnitude * 10, magnitude <= Int.max / 10 {
            magnitude *= 10
        }
        return [2, 4, 10].map { $0 * magnitude }.first { $0 >= value } ?? value
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 15) {
            HStack(spacing: 8) {
                Text(L10n.tr("stats.trend"))
                    .font(.system(size: 16, weight: .semibold))
                Spacer()
                if let hoveredPoint {
                    HStack(spacing: 6) {
                        Text(dateLabel(for: hoveredPoint.date))
                            .foregroundStyle(.secondary)
                        Text(hoveredPoint.count.formatted(.number.locale(L10n.locale)))
                            .fontWeight(.semibold)
                            .monospacedDigit()
                            .foregroundStyle(.primary)
                    }
                    .padding(.horizontal, 8)
                    .padding(.vertical, 3)
                    .background(accent.opacity(0.10), in: Capsule())
                } else {
                    Text(periodTitle)
                        .foregroundStyle(.secondary)
                }
            }
            .font(.system(size: 11))
            .frame(height: 20)

            HStack(alignment: .top, spacing: 10) {
                VStack(alignment: .trailing, spacing: 0) {
                    Text(axisMaximum.formatted(.number.locale(L10n.locale)))
                    Spacer(minLength: 0)
                    if axisMaximum > 1 {
                        Text((axisMaximum / 2).formatted(.number.locale(L10n.locale)))
                        Spacer(minLength: 0)
                    }
                    Text("0")
                }
                .font(.system(size: 10, weight: .medium))
                .monospacedDigit()
                .foregroundStyle(.secondary)
                .frame(width: 34, height: plotHeight)

                VStack(spacing: 8) {
                    ZStack(alignment: .bottom) {
                        VStack(spacing: 0) {
                            gridLine
                            Spacer(minLength: 0)
                            if axisMaximum > 1 {
                                gridLine
                                Spacer(minLength: 0)
                            }
                            gridLine
                        }

                        HStack(alignment: .bottom, spacing: barSpacing) {
                            ForEach(points) { point in
                                VStack(spacing: 0) {
                                    Spacer(minLength: 0)
                                    RoundedRectangle(cornerRadius: points.count > 35 ? 2 : 4)
                                        .fill(point.count == 0 ? accent.opacity(0.12) : accent.opacity(hoveredDate == point.date ? 1 : 0.78))
                                        .frame(height: max(3, plotHeight * CGFloat(point.count) / CGFloat(axisMaximum)))
                                }
                                .frame(maxWidth: .infinity, maxHeight: .infinity)
                                .contentShape(Rectangle())
                                .onHover { isHovering in
                                    if isHovering {
                                        hoveredDate = point.date
                                    } else if hoveredDate == point.date {
                                        hoveredDate = nil
                                    }
                                }
                                .help("\(dateLabel(for: point.date)) · \(point.count.formatted(.number.locale(L10n.locale)))")
                                .accessibilityElement(children: .ignore)
                                .accessibilityLabel(dateLabel(for: point.date))
                                .accessibilityValue(point.count.formatted(.number.locale(L10n.locale)))
                            }
                        }
                        .padding(.horizontal, 2)
                    }
                    .frame(height: plotHeight)

                    axisLabels
                }
            }
        }
        .onChange(of: periodTitle) { _, _ in hoveredDate = nil }
    }

    private var axisLabels: some View {
        let formatter = DateFormatter()
        formatter.locale = L10n.locale
        formatter.setLocalizedDateFormatFromTemplate(isHourly ? "HHmm" : "Md")
        return GeometryReader { geometry in
            let labelCapacity = max(1, Int(geometry.size.width / 56))
            let labelStride = max(1, (points.count + labelCapacity - 1) / labelCapacity)
            let firstLabel = min(points.count / 2, labelStride / 2)
            HStack(spacing: barSpacing) {
                ForEach(points.indices, id: \.self) { index in
                    Color.clear
                        .overlay {
                            if index >= firstLabel, (index - firstLabel).isMultiple(of: labelStride) {
                                Text(formatter.string(from: points[index].date))
                                    .fixedSize()
                            }
                        }
                }
            }
        }
        .frame(height: 13)
        .font(.system(size: 10))
        .foregroundStyle(.secondary)
        .padding(.horizontal, 2)
    }

    private var gridLine: some View {
        Rectangle()
            .fill(Color.primary.opacity(0.10))
            .frame(height: 1)
    }

    private func dateLabel(for date: Date) -> String {
        date.formatted(Date.FormatStyle(date: isHourly ? .omitted : .abbreviated,
                                        time: isHourly ? .shortened : .omitted).locale(L10n.locale))
    }
}

private struct StatisticsDonutSegment: Identifiable {
    let category: ClipboardStatisticsCategory
    let count: Int
    let start: Double
    let end: Double

    var id: ClipboardStatisticsCategory { category }
}

struct ClipboardCategoryDonut: View {
    let counts: [ClipboardStatisticsCategory: Int]
    let total: Int

    private var orderedCategories: [ClipboardStatisticsCategory] {
        ClipboardStatisticsCategory.allCases.sorted {
            let left = counts[$0] ?? 0
            let right = counts[$1] ?? 0
            return left == right ? $0.rawValue < $1.rawValue : left > right
        }
    }

    private var segments: [StatisticsDonutSegment] {
        guard total > 0 else { return [] }
        var start = 0.0
        return orderedCategories.compactMap { category in
            let count = counts[category] ?? 0
            guard count > 0 else { return nil }
            let end = start + Double(count) / Double(total)
            defer { start = end }
            return StatisticsDonutSegment(category: category, count: count, start: start, end: end)
        }
    }

    var body: some View {
        HStack(spacing: 28) {
            ZStack {
                Circle()
                    .stroke(Color.primary.opacity(0.09), lineWidth: 25)
                ForEach(segments) { segment in
                    Circle()
                        .trim(from: segment.start, to: segment.end)
                        .stroke(segment.category.statisticsColor, style: StrokeStyle(lineWidth: 25, lineCap: .butt))
                        .rotationEffect(.degrees(-90))
                }
                VStack(spacing: 3) {
                    Text(total.formatted(.number.locale(L10n.locale)))
                        .font(.system(size: 27, weight: .bold, design: .rounded))
                        .monospacedDigit()
                    Text(L10n.tr("stats.total"))
                        .font(.system(size: 10))
                        .foregroundStyle(.secondary)
                }
            }
            .frame(width: 166, height: 166)
            .padding(12)
            .accessibilityLabel(L10n.tr("stats.breakdown"))
            .accessibilityValue(total.formatted(.number.locale(L10n.locale)))

            VStack(alignment: .leading, spacing: 8) {
                ForEach(orderedCategories) { category in
                    let count = counts[category] ?? 0
                    let share = total > 0 ? Double(count) / Double(total) : 0
                    HStack(spacing: 10) {
                        Image(systemName: category.filter.symbolSystemName ?? "doc")
                            .foregroundStyle(category.statisticsColor)
                            .frame(width: 20)
                            .accessibilityHidden(true)
                        Text(category.filter.title)
                            .foregroundStyle(count > 0 ? .primary : .secondary)
                        Spacer(minLength: 8)
                        Text(count.formatted(.number.locale(L10n.locale)))
                            .fontWeight(.semibold)
                            .monospacedDigit()
                        Text(share.formatted(.percent.locale(L10n.locale).precision(.fractionLength(0...1))))
                            .monospacedDigit()
                            .foregroundStyle(.secondary)
                            .frame(minWidth: 64, alignment: .trailing)
                    }
                    .font(.system(size: 12))
                    .accessibilityElement(children: .combine)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
    }
}
