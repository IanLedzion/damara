// <copyright file="UnitOfWorkBaseTests.cs" company="Ian Ledzion.">
// Copyright © Ian Ledzion. All rights reserved.
// </copyright>

using System;
using Damara.Core.Tests.ObjectInstances;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Damara.Core.Tests;

/// <summary>
/// Tests for <see cref="UnitOfWorkBase"/>.
/// </summary>
[TestClass]
public class UnitOfWorkBaseTests
{
    /// <summary>
    /// A save on a disposed unit of work fails with an <see cref="ObjectDisposedException"/> before
    /// any save handler or the concrete save runs.
    /// </summary>
    [TestMethod]
    public void SaveChanges_AfterDispose_ThrowsObjectDisposedException()
    {
        var unitOfWork = new ChangeTrackingMockUnitOfWork();
        var handlerRan = false;
        unitOfWork.BeforeSaveChanges += (_, _) => handlerRan = true;
        unitOfWork.Dispose();

        var exception = Assert.ThrowsExactly<ObjectDisposedException>(unitOfWork.SaveChanges);

        StringAssert.StartsWith(exception.Message, "Cannot access disposed unit of work", "Message not clear");
        Assert.IsFalse(handlerRan, "Before-save handler ran on a disposed unit of work");
    }
}
