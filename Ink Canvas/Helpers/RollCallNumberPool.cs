using System;
using System.Collections.Generic;
using System.Globalization;

namespace Ink_Canvas.Helpers
{
    internal static class RollCallNumberPool
    {
        public static int GetTotalStudents(Settings settings)
        {
            return settings?.RandSettings?.TotalStudents ?? RandSettings.DefaultTotalStudents;
        }

        public static List<string> Create(int totalStudents)
        {
            int count = RandSettings.NormalizeTotalStudents(totalStudents);
            var result = new List<string>(count);
            for (int number = 1; number <= count; number++)
            {
                result.Add(number.ToString(CultureInfo.InvariantCulture));
            }
            return result;
        }

        public static int NextRandomNumber(Random random, int totalStudents)
        {
            if (random == null) throw new ArgumentNullException(nameof(random));
            return random.Next(1, RandSettings.NormalizeTotalStudents(totalStudents) + 1);
        }
    }
}
